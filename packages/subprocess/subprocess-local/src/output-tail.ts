/** Byte-coordinate tail retention shared by the local output collectors. @module */
import { StringDecoder } from 'node:string_decoder'

const EMPTY = Buffer.alloc(0)

/** Bounded raw bytes with non-consuming reads in whole-stream coordinates. */
export class OutputTail {
  private chunks: Buffer[] = []
  private first = 0
  private headOffset = 0
  private bytes = 0
  private total = 0

  /**
   * @param maxBytes - retained tail limit.
   * @param copy - copy retained bytes so a small tail does not retain a larger input allocation.
   */
  constructor(private readonly maxBytes: number, private readonly copy: boolean) {}

  /** Number of bytes retained in memory. */
  get byteLength(): number { return this.bytes }

  /** Number of bytes observed before tail truncation. */
  get totalBytes(): number { return this.total }

  /** Whether the retained bytes omit an earlier prefix. */
  get truncated(): boolean { return this.total > this.bytes }

  /**
   * Append bytes and retain the exact trailing window.
   * @param chunk - the next bytes in stream order.
   */
  push(chunk: Buffer): void {
    this.pushChunk(chunk, this.copy)
  }

  /**
   * Transfer an exclusively owned buffer without copying its complete bytes.
   * The caller must stop using or mutating the buffer after this call. Copied
   * retention still copies a trimmed fragment to release its larger allocation.
   * @param chunk - the next independently owned bytes in stream order.
   */
  pushOwned(chunk: Buffer): void {
    this.pushChunk(chunk, false)
  }

  private pushChunk(chunk: Buffer, copyInput: boolean): void {
    if (chunk.length === 0) return
    this.total += chunk.length
    if (this.maxBytes === 0) return
    if (chunk.length >= this.maxBytes) {
      const tail = chunk.length === this.maxBytes ? chunk : chunk.subarray(chunk.length - this.maxBytes)
      this.chunks = [copyInput || (this.copy && tail !== chunk) ? Buffer.from(tail) : tail]
      this.first = 0
      this.headOffset = 0
      this.bytes = this.maxBytes
      return
    }
    this.chunks.push(copyInput ? Buffer.from(chunk) : chunk)
    this.bytes += chunk.length
    while (this.bytes > this.maxBytes) {
      const head = this.chunks[this.first] as Buffer
      const available = head.length - this.headOffset
      const excess = this.bytes - this.maxBytes
      if (available <= excess) {
        this.chunks[this.first++] = EMPTY
        this.bytes -= available
        this.headOffset = 0
      } else {
        // A borrowed head can lose one byte at a time without allocating a view for each push.
        if (this.copy) this.chunks[this.first] = Buffer.from(head.subarray(excess))
        else this.headOffset += excess
        this.bytes -= excess
      }
    }
    // Release buffers immediately and move at most one reference per discarded chunk on average.
    if (this.first * 2 >= this.chunks.length) {
      this.chunks = this.chunks.slice(this.first)
      this.first = 0
    }
  }

  /**
   * Borrow retained buffers until the next push; callers must not mutate them.
   * @returns the retained buffers in stream order.
   */
  buffers(): readonly Buffer[] {
    if (this.first === 0 && this.headOffset === 0) return this.chunks
    const retained = this.chunks.slice(this.first)
    if (this.headOffset > 0) retained[0] = (retained[0] as Buffer).subarray(this.headOffset)
    return retained
  }

  /**
   * Read the retained suffix without consuming another reader's position.
   * @param fromByte - whole-stream byte offset.
   * @returns decoded text, next offset, and whether the requested prefix was lost.
   */
  readFrom(fromByte: number): { text: string; nextOffset: number; lossy: boolean } {
    const available = this.total - fromByte
    const length = Math.min(available, this.bytes)
    return { text: this.decodeSuffix(length), nextOffset: this.total, lossy: available > this.bytes }
  }

  /** Locate the first requested byte from the end and carry partial UTF-8 across chunks. */
  private decodeSuffix(length: number): string {
    if (length <= 0) return ''
    const last = this.chunks[this.chunks.length - 1] as Buffer
    if (length === last.length) return last.toString()
    if (length < last.length) return last.toString('utf8', last.length - length)

    let first = this.first
    let offset = this.headOffset
    if (length < this.bytes) {
      first = this.chunks.length
      offset = -length
      while (offset < 0) {
        first--
        offset += (this.chunks[first] as Buffer).length
      }
    }
    const decoder = new StringDecoder('utf8')
    let text = decoder.write((this.chunks[first] as Buffer).subarray(offset))
    for (let i = first + 1; i < this.chunks.length; i++) text += decoder.write(this.chunks[i] as Buffer)
    return text + decoder.end()
  }

  /**
   * Copy the retained bytes and their position in the complete stream.
   * @returns independent tail bytes and total byte count.
   */
  snapshot(): { bytes: Buffer; totalBytes: number } {
    return { bytes: Buffer.concat(this.buffers(), this.bytes), totalBytes: this.total }
  }
}
