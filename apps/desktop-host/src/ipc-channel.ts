/** Parent process IPC transport for Desktop Host: Node IPC by default, or newline-delimited JSON over stdio (`--stdio-ipc`). */

import { EventEmitter } from 'node:events'
import { createInterface, type Interface as ReadlineInterface } from 'node:readline'

/** Bidirectional message channel connecting Desktop Host to its parent shell process. */
export interface ParentIpcChannel {
  /** Whether the parent channel can currently send and receive messages. */
  readonly connected: boolean
  /**
   * Send one JSON-serializable message to the parent process.
   * @param message - Structured message payload.
   * @param callback - Optional completion callback receiving `null` on success or an `Error` on failure.
   * @returns `true` if accepted into the underlying transport, `false` otherwise.
   */
  send(message: object, callback?: (error: Error | null) => void): boolean
  /** Close the channel to further incoming traffic and notify disconnect listeners once. */
  disconnect(): void
  /**
   * Register a listener for incoming parent messages or channel disconnect.
   * @param event - Event name (`'message'` or `'disconnect'`).
   * @param listener - Callback invoked when the event fires.
   * @returns This channel for chaining.
   */
  on(event: 'message', listener: (message: unknown) => void): this
  on(event: 'disconnect', listener: () => void): this
  /**
   * Register a one-shot listener for incoming parent messages or channel disconnect.
   * @param event - Event name (`'message'` or `'disconnect'`).
   * @param listener - Callback invoked at most once when the event fires.
   * @returns This channel for chaining.
   */
  once(event: 'message', listener: (message: unknown) => void): this
  once(event: 'disconnect', listener: () => void): this
  /**
   * Remove a previously registered listener.
   * @param event - Event name (`'message'` or `'disconnect'`).
   * @param listener - Listener previously attached with `on` or `once`.
   * @returns This channel for chaining.
   */
  off(event: 'message', listener: (message: unknown) => void): this
  off(event: 'disconnect', listener: () => void): this
}

/** Options for {@link createStdioIpcChannel}. */
export interface StdioIpcChannelOptions {
  /** Readable stream supplying newline-delimited JSON messages from the parent. Defaults to `process.stdin`. */
  input?: NodeJS.ReadableStream
  /** Writable stream receiving newline-delimited JSON messages for the parent. Defaults to `process.stdout`. */
  output?: NodeJS.WritableStream
  /** Redirect `console.log`/`console.info` (and `process.stdout.write` when attached to `process.stdout`) to `stderr`. */
  redirectConsole?: boolean
}

/**
 * Determine whether `--stdio-ipc` appears before any `--` argument terminator.
 * @param argv - Command-line arguments without executable and script path.
 * @returns `true` when stdio NDJSON IPC mode is requested.
 */
export function hasStdioIpcFlag(argv: readonly string[]): boolean {
  for (const arg of argv) {
    if (arg === '--') return false
    if (arg === '--stdio-ipc') return true
  }
  return false
}

/**
 * Wrap Node's built-in parent IPC (`process.send` / `process.on('message')`).
 * Looks up `process` dynamically on each call so test stubs remain effective.
 * @returns A {@link ParentIpcChannel} delegating to Node process IPC.
 */
export function createProcessIpcChannel(): ParentIpcChannel {
  const channel: ParentIpcChannel = {
    get connected(): boolean {
      return process.connected && typeof process.send === 'function'
    },
    send(message: object, callback?: (error: Error | null) => void): boolean {
      if (!process.connected || typeof process.send !== 'function') {
        callback?.(new Error('IPC channel is disconnected'))
        return false
      }
      return callback === undefined ? process.send(message) : process.send(message, callback)
    },
    disconnect(): void {
      if (process.connected && typeof process.disconnect === 'function') process.disconnect()
    },
    on(event: 'message' | 'disconnect', listener: ((message: unknown) => void) | (() => void)): ParentIpcChannel {
      if (event === 'message') process.on('message', listener)
      else process.on('disconnect', listener as () => void)
      return channel
    },
    once(event: 'message' | 'disconnect', listener: ((message: unknown) => void) | (() => void)): ParentIpcChannel {
      if (event === 'message') process.once('message', listener)
      else process.once('disconnect', listener as () => void)
      return channel
    },
    off(event: 'message' | 'disconnect', listener: ((message: unknown) => void) | (() => void)): ParentIpcChannel {
      if (event === 'message') process.off('message', listener)
      else process.off('disconnect', listener as () => void)
      return channel
    },
  }
  return channel
}

interface StreamLifecycleState {
  readonly readableEnded?: boolean
  readonly writableEnded?: boolean
  readonly destroyed?: boolean
  unref?(): void
}

class StdioIpcChannel implements ParentIpcChannel {
  private readonly emitter = new EventEmitter()
  private readonly rl: ReadlineInterface
  private readonly input: NodeJS.ReadableStream & StreamLifecycleState
  private readonly writeRaw: (chunk: string, encoding: BufferEncoding, cb: (error?: Error | null) => void) => boolean
  private isConnected: boolean

  constructor(options: StdioIpcChannelOptions = {}) {
    const input: NodeJS.ReadableStream & StreamLifecycleState = options.input ?? process.stdin
    const output: NodeJS.WritableStream & StreamLifecycleState = options.output ?? process.stdout
    this.input = input
    this.writeRaw = output.write.bind(output)
    this.isConnected = !(input.readableEnded ?? false)
      && !(input.destroyed ?? false)
      && !(output.writableEnded ?? false)
      && !(output.destroyed ?? false)

    const shouldRedirect = options.redirectConsole ?? (output === process.stdout)
    if (shouldRedirect) {
      const stderrLog = console.error.bind(console)
      console.log = stderrLog
      console.info = stderrLog
      console.debug = stderrLog
      if (output === process.stdout) {
        process.stdout.write = process.stderr.write.bind(process.stderr)
      }
    }

    const onDisconnect = (): void => { this.markDisconnected() }
    this.rl = createInterface({ input, crlfDelay: Infinity })
    this.rl.on('line', (line: string) => {
      const trimmed = line.trim()
      if (trimmed.length === 0) return
      let parsed: unknown
      try {
        parsed = JSON.parse(trimmed)
      } catch (error) {
        console.error('Desktop Host ignored invalid stdio IPC JSON:', error instanceof Error ? error.message : String(error))
        return
      }
      this.emitter.emit('message', parsed)
    })
    // Rely on readline's 'close' so buffered lines flush to 'message' listeners before 'disconnect'.
    this.rl.once('close', onDisconnect)
    input.once('error', onDisconnect)
    output.once('close', onDisconnect)
    output.once('error', onDisconnect)
  }

  get connected(): boolean {
    return this.isConnected
  }

  send(message: object, callback?: (error: Error | null) => void): boolean {
    if (!this.isConnected) {
      callback?.(new Error('IPC channel is disconnected'))
      return false
    }
    let line: string
    try {
      line = `${JSON.stringify(message)}\n`
    } catch (error) {
      callback?.(error instanceof Error ? error : new Error(String(error)))
      return false
    }
    try {
      return this.writeRaw(line, 'utf8', (error?: Error | null) => {
        callback?.(error ?? null)
      })
    } catch (error) {
      this.markDisconnected()
      callback?.(error instanceof Error ? error : new Error(String(error)))
      return false
    }
  }

  disconnect(): void {
    if (!this.isConnected) return
    this.markDisconnected()
    this.rl.close()
    this.input.pause()
    this.input.unref?.()
  }

  on(event: 'message', listener: (message: unknown) => void): this
  on(event: 'disconnect', listener: () => void): this
  on(event: 'message' | 'disconnect', listener: ((message: unknown) => void) | (() => void)): this {
    this.emitter.on(event, listener)
    return this
  }

  once(event: 'message', listener: (message: unknown) => void): this
  once(event: 'disconnect', listener: () => void): this
  once(event: 'message' | 'disconnect', listener: ((message: unknown) => void) | (() => void)): this {
    this.emitter.once(event, listener)
    return this
  }

  off(event: 'message', listener: (message: unknown) => void): this
  off(event: 'disconnect', listener: () => void): this
  off(event: 'message' | 'disconnect', listener: ((message: unknown) => void) | (() => void)): this {
    this.emitter.off(event, listener)
    return this
  }

  private markDisconnected(): void {
    if (!this.isConnected) return
    this.isConnected = false
    this.emitter.emit('disconnect')
  }
}

/**
 * Create a parent IPC channel using newline-delimited JSON over `input`/`output` streams.
 * @param options - Optional custom streams and console redirection toggle.
 * @returns A {@link ParentIpcChannel} over NDJSON stdio streams.
 */
export function createStdioIpcChannel(options?: StdioIpcChannelOptions): ParentIpcChannel {
  return new StdioIpcChannel(options)
}

/**
 * Select the parent IPC channel based on whether `--stdio-ipc` was supplied in `argv`.
 * @param argv - Command-line arguments without executable and script path.
 * @returns A stdio NDJSON channel when `--stdio-ipc` is present, otherwise Node process IPC.
 */
export function createParentIpcChannel(argv: readonly string[] = process.argv.slice(2)): ParentIpcChannel {
  return hasStdioIpcFlag(argv) ? createStdioIpcChannel({ redirectConsole: true }) : createProcessIpcChannel()
}
