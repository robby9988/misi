/** Trajectory Host inspector retaining tool values only for live Session instances. */
import { addAbortListener } from 'node:events'
import { Context } from '@deepseek-ai/cordis'
import z from '@deepseek-ai/schemastery'
import {
  parseMemoryTier,
  readHostMemoryInput,
  resolveMemoryProfile,
  type MemoryTier,
} from '@deepseek-ai/dsh-memory-profile'
import type { ToolCallId } from '@deepseek-ai/dsh-llm'
import type { Session } from '@deepseek-ai/dsh-session'
import type {} from '@deepseek-ai/dsh-tools'
import type {} from '@deepseek-ai/dsh-tool-registry-ptc'
import type {} from '@deepseek-ai/dsh-api-remote-access'
import { Remote, RemoteError, TypertRemoteService } from '@deepseek-ai/dsh-typert-protocol'
import type { JsonValue } from '@deepseek-ai/dsh-util-values'
import type { SessionToolResultRequest, SessionToolResultValue } from './types.ts'

export type { SessionToolResultRequest, SessionToolResultValue } from './types.ts'

const MIB = 1024 ** 2

const DEFAULT_MAX_BYTES_BY_TIER: Record<MemoryTier, number> = {
  low: 8 * MIB,
  balanced: 16 * MIB,
  high: 32 * MIB,
}

/**
 * Resolve the per-Session tool-result byte ceiling for the current host memory profile.
 * @param env - Environment inspected for `DSH_MEMORY_TIER`.
 * @returns Default byte budget (8 MiB low, 16 MiB balanced, 32 MiB high).
 */
export function resolveDefaultToolResultBytes(env: NodeJS.ProcessEnv = process.env): number {
  let tierOverride: MemoryTier | undefined
  try {
    tierOverride = parseMemoryTier(env.DSH_MEMORY_TIER)
  } catch (_invalidEnvTier) {
    // Ignore malformed environment overrides so tool-result inspection still boots.
  }
  const profile = resolveMemoryProfile({ ...readHostMemoryInput(), tierOverride })
  return DEFAULT_MAX_BYTES_BY_TIER[profile.tier]
}

/**
 * Estimate retained byte size of one JSON value, stopping early once the
 * cumulative size exceeds `limit` so oversized payloads never walk fully.
 */
function estimateJsonBytes(value: JsonValue, limit: number): number {
  const stack: JsonValue[] = [value]
  let total = 0
  while (stack.length > 0) {
    const current = stack.pop() as JsonValue
    if (current === null || typeof current === 'boolean') {
      total += 4
    } else if (typeof current === 'number') {
      total += 8
    } else if (typeof current === 'string') {
      total += 16 + current.length * 2
    } else if (Array.isArray(current)) {
      total += 32 + current.length * 8
      if (total > limit) return total
      for (let index = current.length - 1; index >= 0; index -= 1) {
        stack.push(current[index] as JsonValue)
      }
    } else {
      total += 48
      const keys = Object.keys(current)
      total += keys.length * 16
      if (total > limit) return total
      for (let index = keys.length - 1; index >= 0; index -= 1) {
        const key = keys[index] as string
        total += key.length * 2
        if (total > limit) return total
        stack.push(current[key] as JsonValue)
      }
    }
    if (total > limit) return total
  }
  return total
}

interface StoredResult {
  readonly value: JsonValue
  readonly bytes: number
}

interface LiveResults {
  readonly values: Map<ToolCallId | number, StoredResult>
  readonly listeners: Set<(seq?: number) => void>
  totalBytes: number
}

function emptyResults(): LiveResults {
  return { values: new Map(), listeners: new Set(), totalBytes: 0 }
}

/** Count and byte limits for each live Session's transient tool results. */
export interface Config {
  /** Maximum retained results per Session, including values awaiting a result event. */
  maxResultsPerSession: number
  /** Maximum retained bytes per Session across live values; omitted scales with host memory tier (8/16/32 MiB). */
  maxBytesPerSession?: number
}

/** Read-only Remote inspection of tool values produced in this Session lifetime. */
export default class SessionToolResults extends TypertRemoteService {
  static inject = ['remoteAccess', 'sessions', 'typert']
  static Config: z<Partial<Config>, Config> = z.object({
    maxResultsPerSession: z.natural().min(1).default(1000),
    maxBytesPerSession: z.natural().min(1),
  })
  private readonly results = new Map<Session, LiveResults>()
  private readonly lifetime = new AbortController()
  private readonly maxBytesPerSession: number

  /**
   * @param ctx - Owner of the live Session registry and tool result notifications.
   * @param config - Validated per-Session retention limits.
   */
  constructor(ctx: Context, config: Config) {
    super(ctx, 'sessionToolResults', { namespace: 'toolResults' })
    this.maxBytesPerSession = config.maxBytesPerSession ?? resolveDefaultToolResultBytes()
    ctx.on('tools/result', (exec, result) => {
      const session = exec.agent?.session
      if (result.isError || session === undefined || ctx.sessions.get(session.id) !== session) return
      const bytes = estimateJsonBytes(result.value, this.maxBytesPerSession)
      const state = this.forSession(session)
      const existing = state.values.get(exec.callId)
      if (existing !== undefined) {
        state.totalBytes -= existing.bytes
        state.values.delete(exec.callId)
      }
      if (bytes > this.maxBytesPerSession) return
      state.values.set(exec.callId, { value: result.value, bytes })
      state.totalBytes += bytes
      while (state.values.size > config.maxResultsPerSession || state.totalBytes > this.maxBytesPerSession) {
        const oldest = state.values.entries().next()
        /* v8 ignore next -- the loop guard guarantees at least one retained entry exists */
        if (oldest.done) break
        const [oldestKey, removed] = oldest.value
        state.values.delete(oldestKey)
        state.totalBytes -= removed.bytes
        if (typeof oldestKey === 'number') for (const listener of state.listeners) listener(oldestKey)
      }
    }, { global: true })
    ctx.on('session/event', (session, event) => {
      const callId = event.type === 'tool/result' ? event.data.message.toolCallId
        : event.type === 'tool/ptc-dispatch' ? event.data.subCallId : undefined
      if (callId === undefined) return
      const state = this.results.get(session)
      const stored = state?.values.get(callId)
      if (state === undefined || stored === undefined) return
      state.values.delete(callId)
      state.values.set(event.seq, stored)
      for (const listener of state.listeners) listener(event.seq)
    }, { global: true })
    ctx.on('session/disposed', (session) => {
      const state = this.results.get(session)
      if (state === undefined) return
      this.results.delete(session)
      state.values.clear()
      state.totalBytes = 0
      for (const listener of state.listeners) listener()
    }, { global: true })
    ctx.effect(() => () => {
      this.lifetime.abort()
      for (const state of this.results.values()) {
        state.values.clear()
        state.totalBytes = 0
      }
      this.results.clear()
    }, 'tool-results: live values and followers')
  }

  private forSession(session: Session): LiveResults {
    let state = this.results.get(session)
    if (state === undefined) {
      state = emptyResults()
      this.results.set(session, state)
    }
    return state
  }

  private forRequest(request: SessionToolResultRequest): LiveResults {
    const session = this.ctx.sessions.get(request.sessionId)
    return session === undefined ? emptyResults() : this.forSession(session)
  }

  /**
   * Observe one committed result without loading a Session or reading its history.
   * Values disappear on count or byte-budget eviction or when the exact Session
   * instance leaves the registry. A cold read stays unavailable; opening a new
   * stream observes the current instance. Inspection does not extend a result's retention.
   * @param request - Authorized Session identity and durable result event sequence.
   * @param signal - Remote consumer lifetime.
   * @returns Current availability and changes until cancellation or service disposal.
   */
  @Remote({ mode: 'stream' })
  async *watch(request: SessionToolResultRequest, signal: AbortSignal): AsyncIterable<SessionToolResultValue> {
    const lifetime = AbortSignal.any([signal, this.lifetime.signal])
    if (lifetime.aborted) return
    if (!this.ctx.remoteAccess.allows({ kind: 'session', id: request.sessionId })) {
      throw new RemoteError('remote-access/denied', 'Tool result access denied', {
        action: 'toolResults/watch', reason: 'no-allow',
      })
    }
    const state = this.forRequest(request)
    let update = Promise.withResolvers<void>()
    const changed = (seq?: number): void => {
      if (seq === undefined || seq === request.seq) update.resolve()
    }
    state.listeners.add(changed)
    using _cancellation = addAbortListener(lifetime, () => { update.resolve() })
    try {
      while (!lifetime.aborted) {
        const entry = state.values.get(request.seq)
        yield entry === undefined ? { available: false } : { available: true, value: entry.value }
        await update.promise
        update = Promise.withResolvers<void>()
      }
    } finally {
      state.listeners.delete(changed)
    }
  }
}
