/**
 * Host-side transport for the opt-in Go gateway. The supervisor owns one
 * child. Long polls can wait independently of the ordinary RPC write window.
 */
import { spawn as start } from 'node:child_process'
import { constants as cryptoConstants } from 'node:crypto'
import { EventEmitter } from 'node:events'
import { accessSync, constants } from 'node:fs'
import { isIP } from 'node:net'
import { DEFAULT_CIPHERS, DEFAULT_MAX_VERSION, DEFAULT_MIN_VERSION, getCACertificates } from 'node:tls'
import { proxyEnvironmentForChild, proxyRouteFor } from '@deepseek-ai/dsh-http-proxy'
import { TunnelWorker } from '../lib/types/host/tunnel-worker.js'
import { parseViewerRequest } from '../lib/types/viewer-channel.js'
import {
  parseRelayFrame, parseTunnelWorkerCommand, sendFrame, unsupportedFrameRefusal,
} from '@deepseek-ai/dsh-experimental-liveshare-protocol'
import { registrationUrl } from '../lib/types/owner-gateway/registration-url.js'
import { PendingRpc } from '../lib/types/owner-gateway/pending-rpc.js'
import { relayRefusal } from '../lib/types/owner-gateway/relay-refusal.js'

const version = 6
const headerSize = 14
const maxPacket = 1 << 20
const maxBytes = 16 << 20
const maxShares = 256
const maxPending = 4096
const maxSocketPending = 256
const maxSocketBytes = 2 << 20
const windowSize = 2
const pollHeader = 4
const pollIdSize = 8
const timeout = 5000
const add = 1, remove = 2, dial = 3, deliver = 4, disconnect = 5, shutdown = 6, awaitWrite = 7, trustRoots = 8
const deliverPolls = 9
const ready = 10, wantDial = 11, opened = 12, frame = 13, failed = 14, closed = 15, terminal = 16, written = 17
const armBatch = 18, batchReady = 19
const utf8 = new TextDecoder('utf-8', { fatal: true })

function check(condition) {
  if (!condition) throw new Error('Invalid local gateway packet')
}

const transportOverrides = new Set([
  'NODE_OPTIONS', 'NODE_EXTRA_CA_CERTS', 'NODE_TLS_REJECT_UNAUTHORIZED', 'NODE_USE_SYSTEM_CA',
  'NODE_USE_ENV_PROXY', 'SSL_CERT_FILE', 'SSL_CERT_DIR', 'HTTP_PROXY', 'HTTPS_PROXY', 'ALL_PROXY', 'NO_PROXY',
])

function checkTransport(env, secure) {
  if (secure) {
    if (env.NODE_TLS_REJECT_UNAUTHORIZED === '0' || env.NODE_OPTIONS || env.SSL_CERT_FILE || env.SSL_CERT_DIR ||
      env.NODE_USE_SYSTEM_CA === '1' || process.execArgv.some(arg => /^--use-(system|openssl)-ca$/.test(arg)) ||
      DEFAULT_MIN_VERSION !== 'TLSv1.2' || DEFAULT_MAX_VERSION !== 'TLSv1.3' ||
      DEFAULT_CIPHERS !== cryptoConstants.defaultCoreCipherList) {
      throw new Error('Unsupported TLS override for the Go gateway')
    }
    if (env.NODE_EXTRA_CA_CERTS && (env.NODE_EXTRA_CA_CERTS !== process.env.NODE_EXTRA_CA_CERTS ||
      !getCACertificates('extra').length)) throw new Error('Load the extra CA when starting the Host')
    const active = proxyEnvironmentForChild()
    if (Object.keys(active).length && !active.NODE_USE_ENV_PROXY) {
      throw new Error('The Host proxy policy contains an unsupported proxy')
    }
    for (const key of Object.keys(env)) {
      if (!env[key] || !/^(http|https|all)_proxy$/i.test(key)) continue
      if (!active.NODE_USE_ENV_PROXY || (!active.HTTPS_PROXY && !active.https_proxy) ||
        env[key] !== process.env[key]) {
        throw new Error('Install the Host proxy policy before starting the Go gateway')
      }
      if (/^https_proxy$/i.test(key)) validateProxy(env[key])
    }
    return
  }
  for (const key of Object.keys(env)) {
    if (env[key] && transportOverrides.has(key.toUpperCase())) {
      throw new Error('Local gateway cannot honor TLS or proxy overrides')
    }
  }
}

function registration(spec, secure) {
  let url
  try {
    url = registrationUrl(spec)
  } catch {
    return undefined
  }
  if (spec.connection.mode !== 'relay') return undefined
  if (secure) return url.protocol === 'wss:' ? url.href : undefined
  if (url.protocol !== 'ws:' || url.hostname !== '127.0.0.1' || !url.port) return undefined
  return url.href
}

function validateProxy(value) {
  const proxy = URL.parse(value)
  if (!proxy || proxy.pathname !== '/' || proxy.search || proxy.hash ||
    (proxy.protocol === 'https:' && isIP(proxy.hostname.replace(/^\[|\]$/g, ''))) ||
    (proxy.protocol !== 'https:' && (proxy.protocol !== 'http:' || proxy.username || proxy.password))) {
    throw new Error('Go gateway requires HTTP CONNECT or an HTTPS proxy with a DNS name. Authentication requires HTTPS.')
  }
  return proxy.href
}

function transportSnapshot(secure) {
  checkTransport(process.env, secure)
  if (!secure) return undefined
  const roots = getCACertificates('default').join('\n')
  if (!roots || Buffer.byteLength(roots) + headerSize > maxPacket) {
    throw new Error('Go gateway requires a nonempty Host CA set within the IPC limit')
  }
  const original = [...transportOverrides].flatMap(key => [key, key.toLowerCase()])
    .map(key => [key, process.env[key]])
  const policy = proxyEnvironmentForChild()
  return {
    roots,
    proxyFor(relay) {
      const current = proxyEnvironmentForChild()
      if (getCACertificates('default').join('\n') !== roots ||
        original.some(([key, value]) => process.env[key] !== value) ||
        current.NODE_USE_ENV_PROXY !== policy.NODE_USE_ENV_PROXY ||
        Object.keys(policy).some(key => current[key] !== policy[key])) {
        throw new Error('Host transport settings changed. Restart the Go gateway.')
      }
      // Use the original HTTPS origin so the launcher's NO_PROXY and port
      // rules apply to the registration exactly as they do to authority reads.
      const route = proxyRouteFor(new URL(relay))
      return route.proxied ? validateProxy(route.proxy) : undefined
    },
  }
}

class Decoder {
  header = Buffer.alloc(headerSize)
  offset = 0
  length = 0
  payload
  timer

  constructor(onPacket, fail) {
    this.onPacket = onPacket
    this.fail = fail
  }

  push(chunk) {
    let at = 0
    while (at < chunk.length) {
      // Complete packets can be decoded directly during this data event.
      if (this.offset === 0 && chunk.length - at >= headerSize) {
        const length = chunk.readUInt32BE(at)
        check(length >= headerSize && length <= maxPacket && chunk[at + 4] === version)
        if (length <= chunk.length - at) {
          this.onPacket(chunk[at + 5], chunk.readUInt32BE(at + 6), chunk.readUInt32BE(at + 10),
            chunk.subarray(at + headerSize, at + length))
          at += length
          continue
        }
      }
      if (this.offset < headerSize) {
        this.timer ??= setTimeout(this.fail, timeout)
        const copied = chunk.copy(this.header, this.offset, at, at + headerSize - this.offset)
        at += copied
        this.offset += copied
        if (this.offset < headerSize) return
        this.length = this.header.readUInt32BE()
        check(this.length >= headerSize && this.length <= maxPacket && this.header[4] === version)
        this.payload = Buffer.allocUnsafe(this.length - headerSize)
      }
      const copied = chunk.copy(this.payload, this.offset - headerSize, at, at + this.length - this.offset)
      at += copied
      this.offset += copied
      if (this.offset === this.length) {
        clearTimeout(this.timer)
        this.timer = undefined
        this.offset = 0
        this.onPacket(this.header[5], this.header.readUInt32BE(6), this.header.readUInt32BE(10), this.payload)
        this.payload = undefined
      }
    }
  }
}

class Gateway extends EventEmitter {
  connected = true
  slots = new Map()
  shares = new Map()
  pending = new PendingRpc()
  charges = new Map()
  batchedBytes = 0
  bytes = 0
  count = 0
  serial = 0
  writes = 0
  started = false

  constructor(child, transport) {
    super()
    this.transport = transport
    this.child = child
    this.pid = child.pid
    this.stderr = child.stderr
    const abort = () => {
      if (this.connected) this.kill('SIGKILL')
    }
    const decoder = new Decoder((...packet) => this.receive(...packet), abort)
    const startup = setTimeout(abort, timeout)
    this.once('message', () => clearTimeout(startup))
    child.stdout.on('data', chunk => {
      if (!this.connected) return
      try {
        decoder.push(chunk)
      } catch {
        abort()
      }
    })
    child.stdout.on('error', abort)
    child.stdout.on('end', () => {
      if (!child.stdin.writableEnded) abort()
    })
    child.stdin.on('error', abort)
    child.on('spawn', () => this.emit('spawn'))
    child.on('error', error => {
      if (this.pid === undefined) {
        this.connected = false
        this.emit('error', error)
      } else abort()
    })
    child.on('exit', (code, signal) => {
      this.connected = false
      this.emit('exit', code, signal)
    })
    child.on('close', () => {
      clearTimeout(decoder.timer)
      clearTimeout(startup)
      // A failed spawn has no process and emits close without exit. Unblock
      // a concurrent stop that subscribed before the launch error arrived.
      if (this.pid === undefined) this.emit('exit', null, null)
      this.emit('close')
    })
  }

  get exitCode() { return this.child.exitCode }
  get signalCode() { return this.child.signalCode }

  kill(signal) {
    this.connected = false
    return this.child.kill(signal)
  }

  post(op, slot = 0, epoch = 0, payload = '', size = headerSize + Buffer.byteLength(payload)) {
    if (!this.connected) return
    const pipe = this.child.stdin
    if (size > maxPacket || this.writes >= 512 || size + pipe.writableLength > maxBytes) {
      this.kill('SIGKILL')
      return
    }
    const packet = Buffer.allocUnsafe(size)
    packet.writeUInt32BE(size)
    packet[4] = version
    packet[5] = op
    packet.writeUInt32BE(slot, 6)
    packet.writeUInt32BE(epoch, 10)
    if (op === deliverPolls) {
      packet.writeUInt16BE(payload.ids.length, headerSize)
      packet.writeUInt16BE(payload.status, headerSize + 2)
      let offset = headerSize + pollHeader
      for (const id of payload.ids) offset = packet.writeBigUInt64BE(BigInt(id), offset)
      packet.write(payload.body, offset)
    } else if (op === armBatch) packet[headerSize] = payload
    else packet.write(payload, headerSize)
    this.writes++
    let timer
    pipe.write(packet, error => {
      if (timer) clearTimeout(timer)
      this.writes--
      if (error && this.connected) this.kill('SIGKILL')
    })
    // A synchronous write has already left the stream's queue. Its callback
    // still runs on the next tick, but only buffered bytes can stall.
    if (pipe.writableLength) timer = setTimeout(() => this.kill('SIGKILL'), timeout)
  }

  send(value) {
    const command = parseTunnelWorkerCommand(value)
    if (!command || !this.connected) return
    switch (command.type) {
      case 'shutdown':
        this.post(shutdown)
        this.connected = false
        this.child.stdin.end()
        return
      case 'add-share': {
        const { share: spec, registrationToken } = command
        if (this.shares.get(spec.shareId)?.registrationToken === registrationToken) return
        this.drop(spec.shareId)
        const state = { spec, registrationToken, slot: ++this.serial, epoch: 0, url: registration(spec, !!this.transport) }
        if (!state.url || this.shares.size >= maxShares || state.slot > 0xffffffff) {
          this.notify(state, { type: 'share-error', message: 'Go gateway requires a supported Relay and a free slot', reconnectStopped: true })
          return
        }
        this.slots.set(state.slot, state)
        this.shares.set(spec.shareId, state)
        this.post(add, state.slot)
        return
      }
      case 'remove-share':
        this.drop(command.shareId)
        return
      case 'share-rpc-response': {
        const state = this.shares.get(command.shareId)
        if (state?.registrationToken !== command.registrationToken) return
        const request = this.pending.take(command)
        if (!request) return
        const poll = this.release(request)
        if (state.connection === request.owner) {
          if (poll) {
            this.answerPoll(state, command)
            return
          }
          sendFrame(request.owner, { type: 'share-rpc-res', id: command.id, status: command.status, body: command.body })
        }
      }
    }
  }

  notify(state, event) {
    this.emit('message', { ...event, shareId: state.spec.shareId, registrationToken: state.registrationToken })
  }

  release(request) {
    const { size, poll } = this.charges.get(request.token)
    this.releaseSize(request.owner, size)
    this.charges.delete(request.token)
    if (poll) request.owner.polls--
    return poll
  }

  releaseSize(conn, size) {
    this.bytes -= size
    this.count--
    conn.bytes -= size
    conn.count--
  }

  cancel(state, request) {
    if (!this.release(request)) request.owner.available++
    this.notify(state, { type: 'share-rpc-cancel', id: request.id, token: request.token })
  }

  clear(state) {
    const conn = state.connection
    state.connection = undefined
    if (!conn) return
    clearImmediate(conn.flush)
    if (conn.batch) this.batchedBytes -= conn.batch.size
    conn.batch = undefined
    this.finishWindow(conn)
    for (const { size } of conn.waiting.values()) this.releaseSize(conn, size)
    conn.waiting.clear()
    for (const request of this.pending.clear(conn)) this.cancel(state, request)
  }

  overflow(state) {
    this.clear(state)
    this.post(disconnect, state.slot, state.epoch)
  }

  drop(shareId) {
    const state = this.shares.get(shareId)
    if (!state) return
    this.slots.delete(state.slot)
    this.shares.delete(shareId)
    this.post(remove, state.slot)
    this.clear(state)
  }

  // Keep the old window until its acknowledgement arrives so a late
  // notification cannot finish a new one. The Host timer covers pipe stalls.
  batchWindow(shareId, ms) {
    const state = this.shares.get(shareId)
    const conn = state?.connection
    if (!conn || !this.connected || !Number.isInteger(ms) || ms < 1 || ms > 255) return
    if (conn.window) return conn.window.promise
    const { resolve, promise } = Promise.withResolvers()
    const timer = setTimeout(() => {
      conn.window.promise = undefined
      resolve()
    }, ms)
    conn.window = { resolve, promise, timer }
    this.post(armBatch, state.slot, state.epoch, ms, headerSize + 1)
    return promise
  }

  finishWindow(conn) {
    if (!conn.window) return
    clearTimeout(conn.window.timer)
    conn.window.resolve()
    conn.window = undefined
  }

  // Each poll passes through the Host's own ACL and stream checks. Combine
  // only adjacent identical answers for this socket, at most one loop turn.
  answerPoll(state, command) {
    const conn = state.connection
    const body = JSON.stringify(command.body) ?? ''
    const size = headerSize + pollHeader + Buffer.byteLength(body)
    const batch = conn.batch
    if (batch && (batch.status !== command.status || batch.body !== body ||
      batch.size + pollIdSize > maxPacket)) {
      this.flushPolls(state, conn)
    }
    if (size + pollIdSize > maxPacket) {
      this.overflow(state)
      return
    }
    if (!conn.batch) {
      conn.batch = { status: command.status, body, size, ids: [] }
      this.batchedBytes += size
    }
    this.batchedBytes += pollIdSize
    conn.batch.size += pollIdSize
    conn.batch.ids.push(command.id)
    if (!conn.polls || this.batchedBytes >= maxBytes) this.flushPolls(state, conn)
    else conn.flush ??= setImmediate(() => this.flushPolls(state, conn))
  }

  flushPolls(state, conn) {
    if (!conn.batch) return
    clearImmediate(conn.flush)
    conn.flush = undefined
    const batch = conn.batch
    this.batchedBytes -= batch.size
    conn.batch = undefined
    this.post(deliverPolls, state.slot, state.epoch, batch, batch.size)
  }

  receive(op, slot, epoch, payload) {
    if (op === ready) {
      check(!this.started && !slot && !epoch && !payload.length)
      if (this.transport) this.post(trustRoots, 0, 0, this.transport.roots)
      this.started = true
      this.emit('message', { type: 'ready' })
      return
    }
    check(this.started && slot > 0 && slot <= this.serial && epoch > 0)
    const state = this.slots.get(slot)
    if (!state || epoch < state.epoch) return
    if (op === wantDial) {
      check(epoch === state.epoch + 1 && !state.connection && !payload.length)
      state.epoch = epoch
      let proxy
      try {
        proxy = this.transport?.proxyFor(state.spec.relay)
        if (epoch > 1 && proxy !== state.proxy) throw new Error('Relay route changed')
        state.proxy = proxy
      } catch {
        this.drop(state.spec.shareId)
        this.notify(state, { type: 'share-error', message: 'Go gateway rejected the TLS or proxy policy', reconnectStopped: true })
        return
      }
      const config = JSON.stringify({ url: state.url, bearer: state.spec.gatewayToken, owner: state.spec.ownerCredential, proxy })
      if (Buffer.byteLength(config) + headerSize > 16384) {
        this.drop(state.spec.shareId)
        this.notify(state, { type: 'share-error', message: 'Local gateway registration exceeds 16 KiB', reconnectStopped: true })
        return
      }
      this.post(dial, slot, epoch, config)
      return
    }
    check(epoch === state.epoch)
    const credit = op >>> 6
    op &= 63
    const conn = state.connection
    if (credit && conn) {
      check((op === written || op === frame) && credit <= conn.writing)
      conn.writing -= credit
      conn.available += credit
    }
    switch (op) {
      case opened:
        check(!state.connection && !payload.length)
        state.connection = {
          readyState: 1,
          bytes: 0,
          count: 0,
          polls: 0,
          available: windowSize,
          requested: false,
          writing: 0,
          waiting: new Map(),
          send: text => {
            this.flushPolls(state, state.connection)
            const size = headerSize + Buffer.byteLength(text)
            if (size > maxPacket) {
              this.overflow(state)
              return
            }
            state.connection.writing++
            this.post(deliver, slot, epoch, text, size)
          },
        }
        this.notify(state, { type: 'share-connected' })
        return
      case frame:
        if (conn) {
          // Finish the prior replies before the Relay can reuse an id.
          this.flushPolls(state, conn)
          this.handle(state, conn, payload)
          if (credit) this.dispatch(state, conn)
        }
        return
      case batchReady:
        check(!payload.length)
        if (conn) this.finishWindow(conn)
        return
      case written: {
        if (!conn) return
        check(!payload.length && conn.requested && credit)
        conn.requested = false
        this.dispatch(state, conn)
        return
      }
      case closed:
        check(!payload.length)
        this.clear(state)
        this.notify(state, { type: 'share-closed' })
        return
      case failed: {
        const status = Number(utf8.decode(payload))
        check(Number.isInteger(status) && (status === 0 || (status >= 100 && status <= 599)))
        state.lastFailure = status === 0 ? 'Go gateway connection failed'
          : relayRefusal(status) ?? 'relay answered registration status=' + status
        this.notify(state, { type: 'share-error', message: state.lastFailure })
        return
      }
      case terminal: {
        const reason = utf8.decode(payload)
        check(['deadline', 'refused', 'attempts', 'certificate'].includes(reason))
        const message = reason === 'deadline' ? 'automatic reconnect deadline reached'
          : reason === 'certificate' ? 'Go gateway could not verify the TLS certificate'
          : reason === 'attempts' ? 'automatic reconnect attempts exhausted: ' + state.lastFailure : state.lastFailure
        this.drop(state.spec.shareId)
        this.notify(state, { type: 'share-error', message, reconnectStopped: true })
        return
      }
      default:
        throw new Error('Unknown local gateway opcode')
    }
  }

  handle(state, conn, payload) {
    const text = utf8.decode(payload)
    const incoming = parseRelayFrame(text)
    if (!incoming) {
      const refusal = unsupportedFrameRefusal(text)
      if (refusal) this.enqueue(state, conn, refusal, payload.length)
      return
    }
    if (incoming.type === 'share-access-state') {
      if (conn.version !== undefined && incoming.version <= conn.version) return
      conn.version = incoming.version
      state.url = registrationUrl({ ...state.spec, ...incoming, expiresAt: incoming.expiresAt,
        allowsFork: incoming.allowsFork === true }).href
      this.notify(state, incoming)
      return
    }
    const previous = this.pending.cancel(conn, incoming.id)
    if (previous) this.cancel(state, previous)
    const queued = conn.waiting.get(incoming.id)
    if (queued) {
      conn.waiting.delete(incoming.id)
      this.releaseSize(conn, queued.size)
    }
    if (incoming.type === 'share-rpc-cancel') this.dispatch(state, conn)
    else this.enqueue(state, conn, incoming, payload.length)
  }

  enqueue(state, conn, incoming, size) {
    if (state.connection !== conn) return
    if (this.count >= maxPending || this.bytes + size > maxBytes ||
      conn.count >= maxSocketPending || conn.bytes + size > maxSocketBytes) {
      this.overflow(state)
      return
    }
    this.bytes += size
    this.count++
    conn.bytes += size
    conn.count++
    if (incoming.type === 'share-rpc' && incoming.body?.op === 'stream-next' &&
      parseViewerRequest(incoming.body)?.op === 'stream-next') {
      this.admit(state, conn, incoming, size, true)
      this.dispatch(state, conn)
      return
    }
    if (conn.available && !conn.waiting.size) {
      this.admit(state, conn, incoming, size)
      return
    }
    // Refusals have no live RPC to cancel, even if a later request reuses the id.
    const key = incoming.type === 'share-rpc' ? incoming.id : incoming
    conn.waiting.set(key, { incoming, size })
    this.dispatch(state, conn)
  }

  admit(state, conn, incoming, size, poll = false) {
    if (poll) conn.polls++
    else conn.available--
    if (incoming.type === 'share-rpc-res') {
      this.releaseSize(conn, size)
      sendFrame(conn, incoming)
      return
    }
    const request = this.pending.add(state.spec.shareId, incoming.id, conn)
    this.charges.set(request.token, { size, poll })
    this.notify(state, { type: 'share-rpc-request', id: incoming.id, token: request.token,
      body: incoming.body, actor: incoming.actor })
  }

  dispatch(state, conn) {
    while (state.connection === conn && conn.available && conn.waiting.size) {
      const [key, { incoming, size }] = conn.waiting.entries().next().value
      conn.waiting.delete(key)
      this.admit(state, conn, incoming, size)
    }
    if (state.connection === conn && conn.waiting.size && !conn.requested) {
      conn.requested = true
      this.post(awaitWrite, state.slot, state.epoch)
    }
  }
}

/**
 * Start a single transport child with the Host's verified TLS policy or the loopback fixture.
 * @param {string} executable Absolute path to the local Go build.
 * @param {string[]} args Diagnostic arguments.
 * @param {{env: NodeJS.ProcessEnv, parallelism?: number, secure?: boolean}} options Environment, Go scheduler limit and verified TLS selection.
 * @returns The child interface consumed by the built Host supervisor.
 */
export function spawn(executable, args, options) {
  checkTransport(options.env, options.secure)
  return launch(executable, args, options.parallelism, transportSnapshot(options.secure))
}

function launch(executable, args, parallelism, transport) {
  const limit = parallelism ?? (process.platform === 'win32' ? 2 : undefined)
  const env = limit ? { GOMAXPROCS: String(limit) } : {}
  const pipe = process.platform === 'win32' ? 'overlapped' : 'pipe'
  return new Gateway(start(executable, args, {
    env, windowsHide: true, stdio: [pipe, pipe, 'pipe'],
  }), transport)
}

/** Select one Go transport for every worker generation. TLS and loopback modes are disjoint. */
export class GoTunnelWorker extends TunnelWorker {
  /** @param {{ command: {executable: string, args: string[]}, parallelism?: number, secure?: boolean }} options Local build, optional scheduler limit and verified TLS selection. */
  constructor(options) {
    super(options)
    if (!super.launch) throw new Error('Rebuild the LiveShare Host before running the local gateway')
    this.transport = transportSnapshot(options.secure)
    accessSync(options.command.executable, constants.X_OK)
    this.parallelism = options.parallelism
  }

  /**
   * Reject an independent launch snapshot that could route authority reads
   * differently from registrations resolved with the installed proxy policy.
   * @param {(key: string) => {value: string} | undefined} lookup Host Relay environment.
   */
  checkRelayEnvironment(lookup) {
    for (const name of transportOverrides) {
      for (const key of [name, name.toLowerCase()]) {
        if (lookup(key)?.value !== process.env[key]) {
          throw new Error('Go gateway requires the same Relay environment as the Host')
        }
      }
    }
  }

  /** Share a short Windows timer among the streams of one active socket. */
  batchWindow(shareId, ms) {
    if (process.platform === 'win32') return this.gateway?.batchWindow(shareId, ms)
  }

  launch(command) {
    const gateway = launch(command.executable, command.args, this.parallelism, this.transport)
    this.gateway = gateway
    gateway.once('exit', () => {
      if (this.gateway === gateway) this.gateway = undefined
    })
    return gateway
  }
}
