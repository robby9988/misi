/** Byte-coordinate tail retention shared by the local output collectors. @module */
import { StringDecoder } from 'node:string_decoder'

const EMPTY = Buffer.alloc(0)

/** Group adjacent complete chunks up to the write limit without splitting an existing allocation. */
function* prefixBatches(chunks: readonly Buffer[], limit: number): Iterable<Buffer> {
  let start = 0
  while (start < chunks.length) {
    const first = chunks[start] as Buffer
    let length = first.length
    let end = start + 1
    while (end < chunks.length && length + (chunks[end] as Buffer).length <= limit) {
      length += (chunks[end++] as Buffer).length
    }
    yield end === start + 1 ? first : Buffer.concat(chunks.slice(start, end), length)
    start = end
  }
}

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
   * Transfer an exclusively owned buffer for retention.
   * A full owned window can reuse expired bytes for subsequent appends.
   * Only the returned buffer belongs to the caller after this call.
   * @param chunk - the next independently owned bytes in stream order.
   * @returns a retired full-size allocation for the next input, when available.
   */
  pushOwned(chunk: Buffer): Buffer | undefined {
    const retired = this.copy && chunk.length === this.maxBytes ? this.chunks[this.first] : undefined
    this.pushChunk(chunk, false)
    return retired?.length === this.maxBytes ? retired : undefined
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
    if (this.copy && this.bytes === this.maxBytes) {
      // Only a split owned head wraps. Its expired prefix holds the newest
      // bytes until eviction reaches the next chunk. Whole chunks can still
      // transfer ownership, even after a run of one-byte appends.
      const head = this.chunks[this.first] as Buffer
      if (chunk.length < head.length - this.headOffset) {
        chunk.copy(head, this.headOffset)
        this.headOffset += chunk.length
        return
      }
      if (this.headOffset > 0) this.chunks.push(Buffer.from(head.subarray(0, this.headOffset)))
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
    if (this.headOffset > 0) {
      const head = retained[0] as Buffer
      retained[0] = head.subarray(this.headOffset)
      if (this.copy) retained.push(head.subarray(0, this.headOffset))
    }
    return retained
  }

  /**
   * Borrow the complete prefix immediately before the first overflow. A
   * prefix larger than one batch is packed lazily as writes complete.
   * @param limit - maximum number of bytes to combine in one allocation.
   * @returns ordered batches valid until the next append.
   */
  spillPrefix(limit: number): Iterable<Buffer> {
    if (this.chunks.length < 2) return this.chunks
    const batches = prefixBatches(this.chunks, limit)
    if (!this.copy || this.bytes > limit) return batches
    this.chunks = Array.from(batches)
    return this.chunks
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
    const wrapped = this.copy ? this.headOffset : 0
    const last = this.chunks[wrapped > 0 ? this.first : this.chunks.length - 1] as Buffer
    const end = wrapped || last.length
    if (length <= end) return last.toString('utf8', end - length, end)

    let first = this.first
    let offset = this.headOffset
    if (length < this.bytes) {
      first = this.chunks.length
      offset = wrapped - length
      while (offset < 0) {
        first--
        offset += (this.chunks[first] as Buffer).length
      }
    }
    const decoder = new StringDecoder('utf8')
    let text = decoder.write((this.chunks[first] as Buffer).subarray(offset))
    for (let i = first + 1; i < this.chunks.length; i++) text += decoder.write(this.chunks[i] as Buffer)
    return text + (wrapped > 0 ? decoder.end(last.subarray(0, wrapped)) : decoder.end())
  }

  /**
   * Copy the retained bytes and their position in the complete stream.
   * @returns independent tail bytes and total byte count.
   */
  snapshot(): { bytes: Buffer; totalBytes: number } {
    return { bytes: Buffer.concat(this.buffers(), this.bytes), totalBytes: this.total }
  }
}
