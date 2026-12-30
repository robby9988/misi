/**
 * LSP base-protocol framing: `Content-Length`-delimited JSON-RPC over a byte stream. The encoder
 * produces one framed buffer; the decoder buffers incoming bytes and yields complete message bodies,
 * bounding the header and total message size so a hostile or broken server cannot exhaust memory.
 * @module @deepseek-ai/dsh-lsp-stdio/framing
 */

import { LspError } from '@deepseek-ai/dsh-lsp'

/** Byte length of the `\r\n\r\n` header/body separator in the LSP base protocol. */
const HEADER_SEPARATOR_BYTES = 4
const CR = 0x0d
const LF = 0x0a

/** Cap on the header section so a server that never sends the separator cannot grow the buffer forever. */
const MAX_HEADER_BYTES = 1 << 16

/**
 * Encode one JSON-RPC message as a framed LSP buffer (`Content-Length: N\r\n\r\n<utf-8 json>`).
 * @param message - the JSON-RPC message object to serialize.
 * @returns the framed bytes ready to write to the server's stdin.
 */
export function encodeMessage(message: unknown): Buffer {
  const body = Buffer.from(JSON.stringify(message), 'utf8')
  const header = Buffer.from(`Content-Length: ${body.length}\r\n\r\n`, 'ascii')
  return Buffer.concat([header, body])
}

/**
 * A streaming decoder for `Content-Length`-framed JSON-RPC. Feed it stdout chunks; it returns any
 * whole message bodies that completed. Chunks accumulate without copying until a full header or
 * message body is available, parsing only `Content-Length` and ignoring other headers.
 */
export class MessageDecoder {
  private readonly chunks: Buffer[] = []
  private headOffset = 0
  private bufferedBytes = 0
  private expectedBodyBytes: number | undefined
  private readonly maxMessageBytes: number

  /**
   * @param maxMessageBytes - reject any single framed body larger than this (guards memory).
   */
  constructor(maxMessageBytes: number) {
    this.maxMessageBytes = maxMessageBytes
  }

  /**
   * Append a chunk and return every message body that is now complete.
   * @param chunk - raw bytes from the server's stdout.
   * @returns the parsed JSON bodies, in arrival order (possibly empty).
   * @throws LspError `LSP_PROTOCOL_ERROR` when a header or body is malformed, or
   *   `LSP_MESSAGE_TOO_LARGE` when a body exceeds `maxMessageBytes`.
   */
  push(chunk: Buffer): unknown[] {
    if (chunk.length > 0) {
      this.chunks.push(chunk)
      this.bufferedBytes += chunk.length
    }
    const messages: unknown[] = []
    for (;;) {
      const step = this.next()
      if (!step.ready) break
      messages.push(step.message)
    }
    return messages
  }

  /** Parse and consume the next complete message, or report that more bytes are needed. */
  private next(): { ready: false } | { ready: true; message: unknown } {
    if (this.expectedBodyBytes === undefined) {
      const separator = this.findHeaderSeparator()
      if (separator < 0) {
        if (this.bufferedBytes > MAX_HEADER_BYTES) {
          throw protocolError(`LSP header exceeded ${MAX_HEADER_BYTES} bytes without a terminator`)
        }
        return { ready: false }
      }
      if (separator > MAX_HEADER_BYTES) {
        throw protocolError(`LSP header exceeded ${MAX_HEADER_BYTES} bytes`)
      }
      const headerText = this.consume(separator).toString('ascii')
      this.discard(HEADER_SEPARATOR_BYTES)
      const contentLength = parseContentLength(headerText)
      if (contentLength > this.maxMessageBytes) {
        throw new LspError(
          `LSP message length ${contentLength} exceeds the ${this.maxMessageBytes}-byte limit`,
          'LSP_MESSAGE_TOO_LARGE',
        )
      }
      this.expectedBodyBytes = contentLength
    }
    if (this.bufferedBytes < this.expectedBodyBytes) return { ready: false }
    const bodyLength = this.expectedBodyBytes
    this.expectedBodyBytes = undefined
    const body = this.consume(bodyLength).toString('utf8')
    try {
      return { ready: true, message: JSON.parse(body) }
    } catch (error) {
      /* v8 ignore next -- JSON.parse throws a SyntaxError (an Error); the String() fallback is defensive. */
      throw protocolError(
        `LSP message body was not valid JSON: ${error instanceof Error ? error.message : String(error)}`,
        { cause: error },
      )
    }
  }

  /**
   * Scan queued chunks for `\r\n\r\n` without concatenating them, handling separators split across
   * arbitrary chunk boundaries.
   */
  private findHeaderSeparator(): number {
    let matched = 0
    let scanned = 0
    let isFirst = true
    for (const chunk of this.chunks) {
      let index = isFirst ? this.headOffset : 0
      isFirst = false
      while (index < chunk.length) {
        if (matched === 0) {
          const nextCr = chunk.indexOf(CR, index)
          if (nextCr < 0) {
            scanned += chunk.length - index
            break
          }
          scanned += nextCr - index + 1
          index = nextCr + 1
          matched = 1
          continue
        }
        const byte = chunk.readUInt8(index)
        index += 1
        scanned += 1
        if (byte === CR) {
          matched = matched === 2 ? 3 : 1
        } else if (byte === LF) {
          if (matched === 3) return scanned - HEADER_SEPARATOR_BYTES
          matched = matched === 1 ? 2 : 0
        } else {
          matched = 0
        }
      }
    }
    return -1
  }

  /** Consume `length` bytes from the head of the chunk queue, concatenating at most once. */
  private consume(length: number): Buffer {
    if (length === 0) return Buffer.alloc(0)
    const parts: Buffer[] = []
    let remaining = length
    let consumedChunks = 0
    let nextHeadOffset = this.headOffset
    for (const current of this.chunks) {
      const start = consumedChunks === 0 ? this.headOffset : 0
      const available = current.length - start
      if (consumedChunks === 0 && available >= length) {
        this.headOffset = start + length
        this.bufferedBytes -= length
        if (this.headOffset === current.length) {
          this.chunks.shift()
          this.headOffset = 0
        }
        return current.subarray(start, start + length)
      }
      if (available <= remaining) {
        parts.push(start === 0 ? current : current.subarray(start))
        remaining -= available
        consumedChunks += 1
        nextHeadOffset = 0
        if (remaining === 0) break
      } else {
        parts.push(current.subarray(start, start + remaining))
        nextHeadOffset = start + remaining
        break
      }
    }
    this.chunks.splice(0, consumedChunks)
    this.headOffset = nextHeadOffset
    this.bufferedBytes -= length
    return Buffer.concat(parts, length)
  }

  /** Drop `length` bytes from the head of the chunk queue without allocating a combined buffer. */
  private discard(length: number): void {
    let remaining = length
    let consumedChunks = 0
    let nextHeadOffset = this.headOffset
    for (const current of this.chunks) {
      const start = consumedChunks === 0 ? this.headOffset : 0
      const available = current.length - start
      if (available <= remaining) {
        remaining -= available
        consumedChunks += 1
        nextHeadOffset = 0
        if (remaining === 0) break
      } else {
        nextHeadOffset = start + remaining
        break
      }
    }
    if (consumedChunks > 0) this.chunks.splice(0, consumedChunks)
    this.headOffset = nextHeadOffset
    this.bufferedBytes -= length
  }
}

/** Read the `Content-Length` header value (case-insensitive), rejecting a missing or non-numeric one. */
function parseContentLength(headerText: string): number {
  for (const line of headerText.split('\r\n')) {
    const colon = line.indexOf(':')
    if (colon < 0) continue
    if (line.slice(0, colon).trim().toLowerCase() !== 'content-length') continue
    const value = Number(line.slice(colon + 1).trim())
    if (!Number.isInteger(value) || value < 0) {
      throw protocolError(`invalid Content-Length header: ${JSON.stringify(line)}`)
    }
    return value
  }
  throw protocolError(`LSP header block missing Content-Length: ${JSON.stringify(headerText)}`)
}

/** A framing failure: the server's byte stream no longer follows the LSP base protocol. */
function protocolError(message: string, options?: ErrorOptions): LspError {
  return new LspError(message, 'LSP_PROTOCOL_ERROR', options)
}
