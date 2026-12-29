/** Persistent Remote browser credentials, independent of Token authentication and runtime Peers. */

import { createHash, createHmac, randomBytes, timingSafeEqual } from 'node:crypto'
import { credentialKey } from '@deepseek-ai/dsh-credentials'
import type { CredentialProvider, CredentialRecord } from '@deepseek-ai/dsh-credentials'
import { HarnessError } from '@deepseek-ai/dsh-error'
import { z } from 'zod'
import type { RemoteBrowserSession, RemoteBrowserSessionId } from './types.ts'
import type { ConnectionTrustRequest } from '@deepseek-ai/dsh-client-connection'
import { decodeBase64Url as decode, encodeBase64Url as encode } from './base64.ts'

const RECORD_KEY = credentialKey('client-remote-connection', 'browser-session')
const VERSION = 1
const SECRET_BYTES = 32
const DAY_MILLISECONDS = 86_400_000
const MAX_DATE_MILLISECONDS = 8_640_000_000_000_000

type AuthenticationErrorCode =
  | 'REMOTE_AUTH_CREDENTIAL_CORRUPT'
  | 'REMOTE_AUTH_CREDENTIAL_UNAVAILABLE'
  | 'REMOTE_AUTH_CREDENTIAL_FAILED'
  | 'REMOTE_AUTH_INVALID_LIFETIME'

class RemoteAuthenticationError extends HarnessError {
  constructor(message: string, code: AuthenticationErrorCode, options?: ErrorOptions) {
    super(message, code, options)
    this.name = 'RemoteAuthenticationError'
  }
}

interface CookiePayload {
  readonly nonce?: string
  readonly version: typeof VERSION
  readonly authority: string
  readonly issuedAt: number
  readonly expiresAt: number
}

function record(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value)
}

const sessionSchema = z.strictObject({
  id: z.string().regex(/^[A-Za-z0-9_-]{43}$/u).transform(id => id as RemoteBrowserSessionId),
  authority: z.string().refine(value => URL.canParse(value) && new URL(value).origin === value),
  browser: z.enum(['Edge', 'Firefox', 'Chrome', 'Safari', 'Opera', 'Browser']),
  issuedAt: z.int().nonnegative(),
  expiresAt: z.int().max(MAX_DATE_MILLISECONDS),
  revoked: z.boolean(),
}).refine(row => row.issuedAt < row.expiresAt)

type Login = z.infer<typeof sessionSchema>

function browserFamily(request: ConnectionTrustRequest): Login['browser'] {
  const agent = header(request.headers, 'user-agent') ?? ''
  if (/Edg(?:e|A|iOS)?\//u.test(agent)) return 'Edge'
  if (/(?:Firefox|FxiOS)\//u.test(agent)) return 'Firefox'
  if (/OPR\//u.test(agent)) return 'Opera'
  if (/(?:Chrome|CriOS)\//u.test(agent)) return 'Chrome'
  return agent.includes('Safari/') ? 'Safari' : 'Browser'
}

interface Grant {
  readonly secret: Buffer
  readonly sessions: Login[]
}

function readGrant(value: CredentialRecord | undefined): Grant | undefined {
  if (value === undefined) return undefined
  if (value.kind !== 'grant' || !record(value.payload)
    || value.payload.version !== VERSION || Object.keys(value.payload).some(key => !['version', 'secret', 'sessions'].includes(key))
    || typeof value.payload.secret !== 'string') {
    throw new RemoteAuthenticationError(
      'Remote browser-session credentials have an unsupported format; restore the credential record before enabling Remote login.',
      'REMOTE_AUTH_CREDENTIAL_CORRUPT',
    )
  }
  const secret = decode(value.payload.secret)
  if (secret?.byteLength !== SECRET_BYTES) {
    throw new RemoteAuthenticationError(
      'Remote browser-session credentials contain an invalid signing key; restore the credential record before enabling Remote login.',
      'REMOTE_AUTH_CREDENTIAL_CORRUPT',
    )
  }
  const rows = z.array(sessionSchema).default([]).safeParse(value.payload.sessions)
  if (!rows.success || new Set(rows.data.map(row => row.id)).size !== rows.data.length) {
    throw new RemoteAuthenticationError('Restore the damaged Remote login list.', 'REMOTE_AUTH_CREDENTIAL_CORRUPT')
  }
  return { secret, sessions: rows.data }
}

async function initializeGrant(credentials: CredentialProvider): Promise<Grant> {
  const payload = { version: VERSION, secret: encode(randomBytes(SECRET_BYTES)) }
  let stored: CredentialRecord | undefined
  try {
    stored = await credentials.modifyRecord(RECORD_KEY, (current) => {
      if (current !== undefined) {
        readGrant(current)
        return Promise.resolve(undefined)
      }
      return Promise.resolve({ kind: 'grant', payload })
    })
  } catch (error) {
    if (error instanceof HarnessError) throw error
    throw new RemoteAuthenticationError(
      'Remote browser-session credentials could not be loaded; check the credential provider before enabling Remote login.',
      'REMOTE_AUTH_CREDENTIAL_FAILED',
      { cause: error },
    )
  }
  const grant = readGrant(stored)
  if (grant === undefined) {
    throw new RemoteAuthenticationError(
      'Remote browser-session credentials were not saved; configure a writable credential provider before enabling Remote login.',
      'REMOTE_AUTH_CREDENTIAL_UNAVAILABLE',
    )
  }
  return grant
}

function header(headers: ConnectionTrustRequest['headers'], name: string): string | undefined {
  if (headers instanceof Headers) return headers.get(name) ?? undefined
  const value = headers[name]
  return typeof value === 'string' ? value : undefined
}

function audience(request: ConnectionTrustRequest, secure: boolean): string | undefined {
  const host = header(request.headers, 'host')
  if (host === undefined || host.length === 0 || /[\s/\\?#@]/u.test(host)) return undefined
  try {
    return new URL(`${secure ? 'https:' : 'http:'}//${host}`).origin
  } catch (_invalidHost) {
    return undefined
  }
}

function cookieName(authority: string): string {
  return `dsh-remote-${encode(createHash('sha256').update(authority).digest())}`
}

function cookieValue(value: string, name: string): string | undefined {
  let found: string | undefined
  for (const part of value.split(';')) {
    const at = part.indexOf('=')
    if (at === -1 || part.slice(0, at).trim() !== name) continue
    if (found !== undefined) return undefined
    found = part.slice(at + 1).trim()
  }
  return found
}

function parsePayload(body: Buffer): CookiePayload | undefined {
  let value: unknown
  try { value = JSON.parse(body.toString('utf8')) } catch (_invalidJson) { return undefined }
  if (!record(value) || value.version !== VERSION
    || (value.nonce === undefined ? Object.keys(value).length !== 4
      : Object.keys(value).length !== 5 || typeof value.nonce !== 'string' || !/^[A-Za-z0-9_-]{22}$/u.test(value.nonce))
    || typeof value.authority !== 'string'
    || typeof value.issuedAt !== 'number' || !Number.isSafeInteger(value.issuedAt) || value.issuedAt < 0
    || typeof value.expiresAt !== 'number' || !Number.isSafeInteger(value.expiresAt)
    || value.expiresAt > MAX_DATE_MILLISECONDS) return undefined
  return { version: VERSION, authority: value.authority, issuedAt: value.issuedAt, expiresAt: value.expiresAt }
}

/** A durable signing key and fixed cookie lifetime for the Remote authentication provider. */
export class RemoteBrowserAuth {
  private readonly secret: Buffer
  private readonly sessions = new Map<RemoteBrowserSessionId, Login>()
  private writes = Promise.resolve()

  private constructor(private readonly credentials: CredentialProvider, grant: Grant, private readonly lifetimeMs: number) {
    this.secret = grant.secret
    for (const row of grant.sessions) if (row.expiresAt > Date.now()) this.sessions.set(row.id, row)
  }

  /**
   * Load or atomically create Remote's signing key without changing an existing key.
   * @param credentials - persistent provider storing Remote's browser-session grant.
   * @param cookieMaxAgeDays - positive whole days for each credential's absolute lifetime.
   * @returns issuer and verifier whose credentials remain valid across plugin and process restarts until expiry.
   * @throws when the stored record is invalid, the provider fails, or the lifetime exceeds supported timestamps.
   */
  static async create(credentials: CredentialProvider, cookieMaxAgeDays: number): Promise<RemoteBrowserAuth> {
    const lifetimeMs = cookieMaxAgeDays * DAY_MILLISECONDS
    if (!Number.isSafeInteger(lifetimeMs) || lifetimeMs <= 0
      || !Number.isInteger(cookieMaxAgeDays) || Date.now() + lifetimeMs > MAX_DATE_MILLISECONDS) {
      throw new RemoteAuthenticationError(
        'Remote cookieMaxAgeDays must be positive whole days within the supported timestamp range.',
        'REMOTE_AUTH_INVALID_LIFETIME',
      )
    }
    return new RemoteBrowserAuth(credentials, await initializeGrant(credentials), lifetimeMs)
  }

  /**
   * Sign a Remote browser credential after the caller validates its invitation or approval.
   * @param request - request whose Host selects the signed audience; source policy is checked by the caller's route.
   * @param secure - whether the receiving listener serves HTTPS; selects the audience and Secure attribute.
   * @returns Set-Cookie, or undefined when Host cannot identify an audience. This method does not authenticate the caller.
   */
  createSessionCookie(request: ConnectionTrustRequest, secure: boolean): string | undefined {
    const authority = audience(request, secure)
    if (authority === undefined) return undefined
    const issuedAt = Date.now()
    const expiresAt = issuedAt + this.lifetimeMs
    const payload: CookiePayload = { version: VERSION, authority, issuedAt, expiresAt, nonce: encode(randomBytes(16)) }
    const body = encode(Buffer.from(JSON.stringify(payload)))
    const signed = `v${VERSION}.${body}`
    const signature = encode(createHmac('sha256', this.secret).update(signed).digest())
    const cookie = `${cookieName(authority)}=${signed}.${signature}; Max-Age=${String(this.lifetimeMs / 1000)}; Path=/; Expires=${new Date(expiresAt).toUTCString()}; HttpOnly; SameSite=Strict`
    return secure ? `${cookie}; Secure` : cookie
  }

  /**
   * Verify one Remote credential without changing its fixed expiry or allocating a Peer.
   * @param request - request carrying Host and Cookie; unrelated cookies are ignored.
   * @param secure - whether the receiving listener serves HTTPS; HTTP and HTTPS credentials are isolated.
   * @returns true only for one unambiguous, authentic, unexpired credential for this listener authority.
   */
  isAuthenticated(request: ConnectionTrustRequest, secure: boolean): boolean {
    return this.authenticate(request, secure) !== undefined
  }

  /**
   * @param request - browser request with listener Host and cookies.
   * @param secure - whether the listener uses TLS.
   * @returns an active login, including older cookies first seen on this Host.
   */
  authenticate(request: ConnectionTrustRequest, secure: boolean): Login | undefined {
    const row = this.verify(request, secure)
    if (row === undefined || this.sessions.get(row.id)?.revoked) return undefined
    if (!this.sessions.has(row.id)) this.sessions.set(row.id, row)
    return row
  }

  private verify(request: ConnectionTrustRequest, secure: boolean): Login | undefined {
    const authority = audience(request, secure)
    const cookies = header(request.headers, 'cookie')
    if (authority === undefined || cookies === undefined) return undefined
    const value = cookieValue(cookies, cookieName(authority))
    if (value === undefined) return undefined
    const parts = value.split('.')
    const [version, body, signature] = parts
    if (parts.length !== 3 || version !== `v${VERSION}` || body === undefined || signature === undefined) return undefined
    const supplied = decode(signature)
    const expected = createHmac('sha256', this.secret).update(`${version}.${body}`).digest()
    if (supplied?.byteLength !== expected.byteLength || !timingSafeEqual(supplied, expected)) return undefined
    const bytes = decode(body)
    if (bytes === undefined) return undefined
    const payload = parsePayload(bytes)
    if (payload === undefined || payload.authority !== authority) return undefined
    const now = Date.now()
    if (payload.issuedAt > now || payload.expiresAt <= now || payload.expiresAt - payload.issuedAt > this.lifetimeMs) return undefined
    const id = encode(createHash('sha256').update(value).digest()) as RemoteBrowserSessionId
    return { id, authority, issuedAt: payload.issuedAt, expiresAt: payload.expiresAt, browser: browserFamily(request), revoked: false }
  }

  /**
   * @param request - applicant's original request.
   * @param secure - whether the listener uses TLS.
   * @param cookie - signed Set-Cookie ready for delivery or redelivery.
   * @returns whether the login was saved and remains available.
   */
  async save(request: ConnectionTrustRequest, secure: boolean, cookie: string): Promise<boolean> {
    const headers = { host: header(request.headers, 'host') ?? '', cookie }
    const row = this.verify({ headers }, secure)
    if (row === undefined) return false
    return this.write({ ...row, browser: browserFamily(request) })
  }

  /**
   * @param current - calling login, absent for other authentication providers.
   * @returns active logins, newest first.
   */
  list(current: RemoteBrowserSessionId | undefined): RemoteBrowserSession[] {
    const now = Date.now()
    const rows: RemoteBrowserSession[] = []
    for (const [id, row] of this.sessions) {
      if (row.expiresAt <= now) this.sessions.delete(id)
      else if (!row.revoked && row.issuedAt <= now && row.expiresAt - row.issuedAt <= this.lifetimeMs) {
        const { authority, browser, issuedAt, expiresAt } = row
        rows.push({ id, authority, browser, issuedAt, expiresAt, current: id === current })
      }
    }
    return rows.sort((a, b) => b.issuedAt - a.issuedAt)
  }

  /**
   * @param id - login selected by the owner.
   * @returns true once a new revocation has committed.
   */
  async revoke(id: RemoteBrowserSessionId): Promise<boolean> {
    const row = this.sessions.get(id)
    if (row === undefined || row.revoked || row.expiresAt <= Date.now()) return false
    return this.write({ ...row, revoked: true })
  }

  private write(row: Login): Promise<boolean> {
    const task = this.writes.then(async () => {
      if (row.expiresAt <= Date.now()) return false
      const outcome = { changed: false }
      const stored = await this.credentials.modifyRecord(RECORD_KEY, (current) => {
        const grant = readGrant(current)
        if (grant === undefined || !grant.secret.equals(this.secret)) {
          throw new RemoteAuthenticationError('Reload Remote login after restoring its credentials.', 'REMOTE_AUTH_CREDENTIAL_UNAVAILABLE')
        }
        const now = Date.now()
        const sessions = grant.sessions.filter(item => item.expiresAt > now)
        const previous = sessions.find(item => item.id === row.id)
        if (row.expiresAt <= now || previous?.revoked || (previous && !row.revoked)) return Promise.resolve(undefined)
        outcome.changed = true
        const next = sessions.filter(item => item.id !== row.id)
        next.push(row)
        return Promise.resolve({ kind: 'grant', payload: { version: VERSION, secret: encode(this.secret), sessions: next } })
      })
      if (!outcome.changed && row.expiresAt <= Date.now()) return false
      const saved = readGrant(stored)?.sessions.find(item => item.id === row.id)
      if (saved === undefined || (row.revoked && !saved.revoked)) {
        throw new RemoteAuthenticationError('Check Remote login storage and retry.', 'REMOTE_AUTH_CREDENTIAL_FAILED')
      }
      this.sessions.set(row.id, saved)
      return row.revoked ? outcome.changed : !saved.revoked && saved.expiresAt > Date.now()
    }).catch((error: unknown) => {
      if (error instanceof RemoteAuthenticationError) throw error
      throw new RemoteAuthenticationError('Check Remote login storage and retry.', 'REMOTE_AUTH_CREDENTIAL_FAILED', { cause: error })
    })
    this.writes = task.then(() => undefined, () => undefined)
    return task
  }
}
