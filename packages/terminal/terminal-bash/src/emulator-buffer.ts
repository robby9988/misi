/** UTF-8 input queued behind the single outstanding headless terminal write. */

import { Buffer } from 'node:buffer'

/** Locate controls crossing a byte cut, including an unfinished OSC or CSI. */
const terminalControl = /\x1b(?:\].*?(?:\x07|\x1b\\|$)|\[[\x20-\x3f]*[\x40-\x7e]?|.?)/gs

function continuation(byte: number): boolean {
  return (byte & 0xc0) === 0x80
}

/** Reserve a crossing control before the newest bytes that still fit beside it. */
function retainedTail(data: Buffer, limit: number): Buffer {
  const controls: Buffer[] = []
  let cut = data.length - limit
  if (data.subarray(0, cut).includes(0x1b)) {
    // Latin-1 keeps the regexp indices in bytes, including after multibyte text.
    for (const match of data.toString('latin1').matchAll(terminalControl)) {
      if (match.index >= cut) break
      const end = match.index + match[0].length
      if (end <= cut) continue
      if (cut + match[0].length <= data.length) {
        controls.push(data.subarray(match.index, end))
        cut += match[0].length
      } else {
        // A control larger than the remaining budget cannot be replayed in part.
        cut = end
      }
    }
  }
  while (cut < data.length && continuation(data[cut] as number)) cut++
  controls.push(data.subarray(cut))
  return Buffer.concat(controls)
}

/** Coalesce small reads and evict whole blocks without copying the rest of the backlog. */
export class EmulatorBuffer {
  private readonly chunks: Buffer[] = []
  private tailUsed = 0
  /** UTF-8 bytes waiting for the next emulator write. */
  bytes = 0

  constructor(private readonly limit: number, private readonly chunkBytes: number) {}

  /**
   * Append decoded PTY data, retaining the newest complete UTF-8 characters on overflow.
   * @param text - data also delivered in full to the prompt detector.
   * @returns Number of bytes lost to an overrun.
   */
  append(text: string): number {
    let data: Buffer = Buffer.from(text)
    const total = this.bytes + data.length
    if (total > this.limit) {
      while (this.chunks.length > 0) {
        const head = this.head()
        if (head.includes(0x1b)) break
        const drop = this.bytes + data.length - this.limit
        if (drop < head.length) {
          let start = drop
          while (start < head.length && continuation(head[start] as number)) start++
          if (start < head.length) {
            this.chunks[0] = (this.chunks[0] as Buffer).subarray(start)
            if (this.chunks.length === 1) this.tailUsed -= start
            this.bytes -= start
            break
          }
        }
        this.chunks.shift()
        this.bytes -= head.length
        if (this.bytes + data.length <= this.limit) break
      }
      if (this.bytes + data.length > this.limit) {
        if (this.chunks.length > 0) {
          this.chunks[this.chunks.length - 1] = (this.chunks.at(-1) as Buffer).subarray(0, this.tailUsed)
          data = Buffer.concat([...this.chunks, data])
          this.clear()
        }
        data = retainedTail(data, this.limit)
      }
    }
    this.bytes += data.length
    while (data.length > 0) {
      let tail = this.chunks.at(-1)
      let count = tail === undefined ? 0 : Math.min(data.length, tail.length - this.tailUsed)
      while (count > 0 && count < data.length && continuation(data[count] as number)) count--
      if (tail === undefined || count === 0) {
        if (tail !== undefined) this.chunks[this.chunks.length - 1] = tail.subarray(0, this.tailUsed)
        tail = Buffer.allocUnsafe(this.chunkBytes)
        this.chunks.push(tail)
        this.tailUsed = 0
        count = Math.min(data.length, this.chunkBytes)
        while (count < data.length && continuation(data[count] as number)) count--
      }
      data.copy(tail, this.tailUsed, 0, count)
      this.tailUsed += count
      data = data.subarray(count)
    }
    return total - this.bytes
  }

  private head(): Buffer {
    const first = this.chunks[0] as Buffer
    return this.chunks.length === 1 ? first.subarray(0, this.tailUsed) : first
  }

  /**
   * Remove the next nonempty write from a nonempty backlog.
   * @returns One string bounded by the configured UTF-8 chunk size.
   */
  shift(): string {
    const head = this.head()
    this.chunks.shift()
    this.bytes -= head.length
    return head.toString()
  }

  /** Release queued data when the terminal stops consuming writes. */
  clear(): void {
    this.chunks.length = 0
    this.tailUsed = 0
    this.bytes = 0
  }
}
