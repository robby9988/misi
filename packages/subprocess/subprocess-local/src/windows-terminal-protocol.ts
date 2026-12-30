/** Bounded private messages between the host and the Job-contained ConPTY relay. */

import { Buffer } from 'node:buffer'
import type { SubprocessOutcome } from '@deepseek-ai/dsh-subprocess'

/** Private runner selector; this process is itself a child of the ordinary Job runner. */
export const WINDOWS_TERMINAL_SELECTION = 'windows-terminal' as const
/** The relay consumes this target description before starting node-pty. */
export const WINDOWS_TERMINAL_REQUEST = 'DSH_WINDOWS_TERMINAL_REQUEST' as const
/** Maximum complete UTF-8 JSON frame, including its terminating newline. */
export const TERMINAL_FRAME_BYTES = 256 * 1024
/** Native output is split into bounded binary chunks for framing over the private pipe. */
export const TERMINAL_DATA_BYTES = 32 * 1024
/** Binary frame tag for length-prefixed raw PTY data frames: `[0x01][uint32BE length][payload]`. */
export const TERMINAL_BINARY_DATA_TAG = 0x01 as const
/** Header size in bytes for one length-prefixed binary PTY data frame. */
export const TERMINAL_BINARY_HEADER_BYTES = 5 as const

/** Target-only environment and terminal dimensions received by the private relay. */
export interface WindowsTerminalRequest {
  env: Record<string, string>
  rows: number
  cols: number
  terminalType: string
}

/** Host-to-relay controls; arbitrary terminal bytes stay inside a JSON string. */
export type WindowsTerminalControl =
  | { type: 'write'; data: string }
  | { type: 'resize'; rows: number; cols: number }

/** Relay-to-host events never contain raw process handles. */
export type WindowsTerminalEvent =
  | { type: 'ready'; pid: number }
  | { type: 'data'; data: Buffer }
  | { type: 'data'; base64: string }
  | { type: 'exit'; outcome: SubprocessOutcome }
  | { type: 'error'; message: string }

/** JSON-serializable control or event frame carried over newline-delimited JSON. */
export type WindowsTerminalJsonFrame =
  | WindowsTerminalControl
  | Exclude<WindowsTerminalEvent, { type: 'data'; data: Buffer }>

function object(value: unknown): value is Record<string, unknown> {
  return value !== null && typeof value === 'object' && !Array.isArray(value)
}

function keys(value: Record<string, unknown>, expected: string[]): boolean {
  return Object.keys(value).length === expected.length && expected.every(key => Object.hasOwn(value, key))
}

function positive(value: unknown, maximum: number): value is number {
  return typeof value === 'number' && Number.isSafeInteger(value) && value > 0 && value <= maximum
}

/**
 * Parse a complete target description supplied by the host, without inheriting relay controls.
 * @param text - private environment value removed by the relay before target creation.
 * @returns the validated terminal request.
 */
export function parseWindowsTerminalRequest(text: string | undefined): WindowsTerminalRequest {
  if (text === undefined || Buffer.byteLength(text) > TERMINAL_FRAME_BYTES) throw new Error('Windows terminal request is missing or oversized')
  const value: unknown = JSON.parse(text)
  if (!object(value) || !keys(value, ['env', 'rows', 'cols', 'terminalType'])
    || !object(value.env) || !Object.values(value.env).every(entry => typeof entry === 'string')
    || !positive(value.rows, 32767) || !positive(value.cols, 32767)
    || typeof value.terminalType !== 'string' || value.terminalType.length === 0) {
    throw new Error('Windows terminal request is malformed')
  }
  return { env: value.env as Record<string, string>, rows: value.rows, cols: value.cols, terminalType: value.terminalType }
}

/**
 * Validate one control before invoking a native terminal operation.
 * @param value - decoded private input frame.
 * @returns the permitted write or resize operation.
 */
export function parseWindowsTerminalControl(value: unknown): WindowsTerminalControl {
  if (object(value)) {
    if (value.type === 'write' && keys(value, ['type', 'data']) && typeof value.data === 'string') return { type: 'write', data: value.data }
    if (value.type === 'resize' && keys(value, ['type', 'rows', 'cols']) && positive(value.rows, 32767) && positive(value.cols, 32767)) {
      return { type: 'resize', rows: value.rows, cols: value.cols }
    }
  }
  throw new Error('Windows terminal control is malformed')
}

/**
 * Validate one relay event before exposing its content to the terminal consumer.
 * @param value - decoded private output frame.
 * @returns the permitted lifecycle or output event.
 */
export function parseWindowsTerminalEvent(value: unknown): WindowsTerminalEvent {
  if (object(value)) {
    if (value.type === 'ready' && keys(value, ['type', 'pid']) && positive(value.pid, 0xffffffff)) return { type: 'ready', pid: value.pid }
    if (value.type === 'data') {
      if (keys(value, ['type', 'data']) && Buffer.isBuffer(value.data)
        && value.data.byteLength <= TERMINAL_DATA_BYTES) {
        return { type: 'data', data: value.data }
      }
      if (keys(value, ['type', 'base64']) && typeof value.base64 === 'string'
        && value.base64.length <= Math.ceil(TERMINAL_DATA_BYTES / 3) * 4
        && /^(?:[A-Za-z0-9+/]{4})*(?:[A-Za-z0-9+/]{2}==|[A-Za-z0-9+/]{3}=)?$/u.test(value.base64)) {
        return { type: 'data', base64: value.base64 }
      }
    }
    if (value.type === 'error' && keys(value, ['type', 'message']) && typeof value.message === 'string') return { type: 'error', message: value.message }
    if (value.type === 'exit' && keys(value, ['type', 'outcome']) && object(value.outcome)
      && keys(value.outcome, ['exitCode', 'signal']) && value.outcome.signal === null
      && typeof value.outcome.exitCode === 'number' && Number.isSafeInteger(value.outcome.exitCode)
      && value.outcome.exitCode >= 0 && value.outcome.exitCode <= 0xffffffff) {
      return { type: 'exit', outcome: { exitCode: value.outcome.exitCode, signal: null } }
    }
  }
  throw new Error('Windows terminal event is malformed')
}

/**
 * Serialize a complete JSON control or lifecycle event inside the private frame budget.
 * @param value - trusted event or control to send.
 * @returns newline-terminated JSON.
 */
export function terminalFrame(value: WindowsTerminalJsonFrame): string {
  const frame = `${JSON.stringify(value)}\n`
  if (Buffer.byteLength(frame) > TERMINAL_FRAME_BYTES) throw new Error('Windows terminal frame exceeds its byte limit')
  return frame
}

/**
 * Serialize bounded raw PTY bytes as a length-prefixed binary frame:
 * `[0x01][uint32BE payloadLength][payload]`.
 * @param payload - raw terminal output bytes, at most `TERMINAL_DATA_BYTES`.
 * @returns framed binary buffer ready for the private stdout pipe.
 */
export function terminalDataFrame(payload: Buffer | Uint8Array): Buffer {
  if (payload.byteLength > TERMINAL_DATA_BYTES) {
    throw new Error('Windows terminal binary data frame exceeds its byte limit')
  }
  const frame = Buffer.allocUnsafe(TERMINAL_BINARY_HEADER_BYTES + payload.byteLength)
  frame[0] = TERMINAL_BINARY_DATA_TAG
  frame.writeUInt32BE(payload.byteLength, 1)
  frame.set(payload, TERMINAL_BINARY_HEADER_BYTES)
  return frame
}

/** Strict incremental reader for JSONL frames and length-prefixed binary PTY data frames. */
export class WindowsTerminalFrames {
  private readonly chunks: Buffer[] = []
  private readonly allowBinary: boolean
  private headIndex = 0
  private headOffset = 0
  private bufferedBytes = 0
  private scannedJsonBytes = 0
  private scanChunkIndex = 0
  private scanChunkOffset = 0
  private readonly decoder = new TextDecoder('utf-8', { fatal: true })

  /**
   * @param options - set `allowBinary: false` on control-only pipes that reject binary data frames.
   */
  constructor(options: { allowBinary?: boolean } = {}) {
    this.allowBinary = options.allowBinary ?? true
  }

  private resetJsonScan(): void {
    this.scannedJsonBytes = 0
    this.scanChunkIndex = this.headIndex
    this.scanChunkOffset = this.headOffset
  }

  private chunkAt(index: number): Buffer {
    return this.chunks[index] as Buffer
  }

  private peekByte(): number {
    return this.chunkAt(this.headIndex)[this.headOffset] as number
  }

  private readUInt32BEAt(offset: number): number {
    let chunkIndex = this.headIndex
    let chunkOffset = this.headOffset + offset
    while (chunkOffset >= this.chunkAt(chunkIndex).length) {
      chunkOffset -= this.chunkAt(chunkIndex).length
      chunkIndex += 1
    }
    const chunk = this.chunkAt(chunkIndex)
    if (chunkOffset + 4 <= chunk.length) return chunk.readUInt32BE(chunkOffset)
    let value = 0
    for (let index = 0; index < 4; index += 1) {
      if (chunkOffset >= this.chunkAt(chunkIndex).length) {
        chunkIndex += 1
        chunkOffset = 0
      }
      value = (value * 256) + (this.chunkAt(chunkIndex)[chunkOffset] as number)
      chunkOffset += 1
    }
    return value
  }

  private compact(): void {
    if (this.bufferedBytes === 0) {
      this.chunks.length = 0
      this.headIndex = 0
      this.headOffset = 0
    } else if (this.headIndex >= 64) {
      this.chunks.splice(0, this.headIndex)
      this.headIndex = 0
    }
    this.resetJsonScan()
  }

  private consume(length: number): void {
    let remaining = length
    this.bufferedBytes -= length
    while (remaining > 0) {
      const head = this.chunkAt(this.headIndex)
      const available = head.length - this.headOffset
      if (remaining < available) {
        this.headOffset += remaining
        break
      }
      remaining -= available
      this.headIndex += 1
      this.headOffset = 0
    }
    this.compact()
  }

  private take(length: number): Buffer {
    if (length === 0) return Buffer.alloc(0)
    const head = this.chunkAt(this.headIndex)
    const available = head.length - this.headOffset
    if (length <= available) {
      const slice = head.subarray(this.headOffset, this.headOffset + length)
      this.consume(length)
      return slice
    }
    const out = Buffer.allocUnsafe(length)
    let written = 0
    while (written < length) {
      const chunk = this.chunkAt(this.headIndex)
      const count = Math.min(length - written, chunk.length - this.headOffset)
      chunk.copy(out, written, this.headOffset, this.headOffset + count)
      written += count
      this.bufferedBytes -= count
      this.headOffset += count
      if (this.headOffset === chunk.length) {
        this.headIndex += 1
        this.headOffset = 0
      }
    }
    this.compact()
    return out
  }

  /**
   * Consume bytes, invoking the callback only for complete validated JSON or binary frames.
   * @param chunk - bytes read from the private pipe.
   * @param accept - synchronous recipient for each decoded frame.
   */
  push(chunk: Buffer, accept: (value: unknown) => void): void {
    if (chunk.length === 0) return
    const wasEmpty = this.bufferedBytes === 0
    this.chunks.push(chunk)
    this.bufferedBytes += chunk.length
    if (wasEmpty) this.resetJsonScan()

    while (this.bufferedBytes > 0) {
      if (this.peekByte() === TERMINAL_BINARY_DATA_TAG) {
        if (!this.allowBinary) throw new Error('Windows terminal control is malformed')
        if (this.bufferedBytes < TERMINAL_BINARY_HEADER_BYTES) return
        const payloadLength = this.readUInt32BEAt(1)
        if (payloadLength > TERMINAL_DATA_BYTES) {
          throw new Error('Windows terminal binary data frame exceeds its byte limit')
        }
        if (this.bufferedBytes < TERMINAL_BINARY_HEADER_BYTES + payloadLength) return
        this.consume(TERMINAL_BINARY_HEADER_BYTES)
        const payload = this.take(payloadLength)
        accept({ type: 'data', data: payload })
        continue
      }

      let newlineFound = false
      while (this.scanChunkIndex < this.chunks.length) {
        const current = this.chunkAt(this.scanChunkIndex)
        const newline = current.indexOf(10, this.scanChunkOffset)
        if (newline !== -1) {
          const lineBytes = this.scannedJsonBytes + (newline - this.scanChunkOffset)
          if (lineBytes + 1 > TERMINAL_FRAME_BYTES) {
            throw new Error('Windows terminal frame exceeds its byte limit')
          }
          const bytes = this.take(lineBytes)
          this.consume(1)
          accept(JSON.parse(this.decoder.decode(bytes)))
          newlineFound = true
          break
        }
        this.scannedJsonBytes += current.length - this.scanChunkOffset
        this.scanChunkIndex += 1
        this.scanChunkOffset = 0
      }
      if (!newlineFound) {
        if (this.bufferedBytes + 1 > TERMINAL_FRAME_BYTES) {
          throw new Error('Windows terminal frame exceeds its byte limit')
        }
        return
      }
    }
  }

  /** Reject a transport ending in the middle of a frame. */
  end(): void {
    if (this.bufferedBytes !== 0) throw new Error('Windows terminal pipe ended with an incomplete frame')
  }
}
