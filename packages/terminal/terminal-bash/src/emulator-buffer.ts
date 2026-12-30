/** UTF-8 input queued behind the single outstanding headless terminal write. */

import { Buffer } from 'node:buffer'
import { existsSync } from 'node:fs'
import { createLazyRequire } from '@deepseek-ai/dsh-lazy-require'

type PrefixScanner = (prefix: Buffer) => boolean

const kernel = '../../../../native/kernel/lib/win32-x64/dsh_kernel_napi.node'
const loadScanner = createLazyRequire<{ canEvictPrefix: PrefixScanner }>(
  existsSync(new URL(kernel, import.meta.url)) ? kernel : '../native/dsh_terminal_native.node',
  import.meta.url,
)

function completePrefix(prefix: Buffer): boolean {
  return crossingControl(prefix, prefix.length) === undefined
}

function selectScanner(): PrefixScanner {
  if (process.env.FAST_ANYTHING_DISABLE) return completePrefix
  let addon: ReturnType<typeof loadScanner>
  try {
    addon = loadScanner()
  } catch (_unavailableAddon) {
    // Source checkouts and published packages can run without a matching local binary.
    return completePrefix
  }
  return typeof addon.canEvictPrefix === 'function' ? addon.canEvictPrefix : completePrefix
}

function continuation(byte: number): boolean {
  return (byte & 0xc0) === 0x80
}

/** One past the block signals that the next block may continue the control. */
function controlEnd(data: Buffer, escape: number): number {
  const kind = data[escape + 1]
  let end = escape + 2
  if (kind === 0x5d) { // OSC ends with BEL or ESC backslash.
    for (; end < data.length; end++) {
      if (data[end] === 7) return end + 1
      if (data[end] === 0x1b && data[end + 1] === 0x5c) return end + 2
    }
    return end + 1
  }
  if (kind === 0x5b) { // CSI parameters, intermediates and optional final byte.
    for (; end < data.length; end++) {
      const byte = data[end] as number
      if (byte < 0x20 || byte > 0x7e) return end
      if (byte >= 0x40) return end + 1
    }
    return end + 1
  }
  return end
}

/** Only inspect controls starting in the prefix about to be evicted. */
function crossingControl(data: Buffer, cut: number, from = 0): { start: number; end: number } | undefined {
  const prefix = cut === data.length ? data : data.subarray(0, cut)
  let start = prefix.indexOf(0x1b, from)
  while (start !== -1) {
    const end = controlEnd(data, start)
    if (end > cut) return { start, end }
    start = prefix.indexOf(0x1b, end)
  }
  return undefined
}

/** Reserve a crossing control before the newest bytes that still fit beside it. */
function retainedTail(data: Buffer, limit: number): Buffer {
  const controls: Buffer[] = []
  let cut = data.length - limit
  let from = 0
  for (;;) {
    const crossing = crossingControl(data, cut, from)
    if (crossing === undefined) break
    from = Math.min(crossing.end, data.length)
    const length = from - crossing.start
    if (cut + length <= data.length) {
      controls.push(data.subarray(crossing.start, from))
      cut += length
    } else {
      // A control larger than the remaining budget cannot be replayed in part.
      cut = from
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
  private scanPrefix?: PrefixScanner
  /** Bytes at the end known to contain no escapes. */
  private plainTail = 0
  /** UTF-8 bytes waiting for the next emulator write. */
  bytes = 0

  constructor(private readonly limit: number, private readonly chunkBytes: number) {}

  /**
   * Append decoded PTY data, retaining the newest complete UTF-8 characters on overflow.
   * @param text - data also delivered in full to the prompt detector.
   * @returns Number of bytes lost to an overrun.
   */
  append(text: string): number {
    const length = Buffer.byteLength(text)
    const total = this.bytes + length
    let data: Buffer | undefined
    if (total > this.limit) {
      while (this.chunks.length > 0) {
        const head = this.head()
        const drop = this.bytes + length - this.limit
        if (this.plainTail < this.bytes && head.includes(0x1b)) {
          // Partial eviction repacks subsequent writes. Preserve those write boundaries for xterm.
          if (drop !== head.length) break
          this.scanPrefix ??= selectScanner()
          if (!this.scanPrefix(head)) break
        }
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
        if (this.bytes + length <= this.limit) break
      }
      if (this.bytes + length > this.limit) {
        data = Buffer.from(text)
        if (this.chunks.length > 0) {
          this.chunks[this.chunks.length - 1] = (this.chunks.at(-1) as Buffer).subarray(0, this.tailUsed)
          data = Buffer.concat([...this.chunks, data])
          this.clear()
        }
        data = retainedTail(data, this.limit)
      }
    }
    this.plainTail = data !== undefined || text.includes('\x1b') ? 0 : Math.min(this.bytes, this.plainTail) + length
    let last = this.chunks.at(-1)
    if (data === undefined && length > 0 && length <= this.chunkBytes
      && (last === undefined || this.tailUsed === last.length)) {
      last = this.newChunk()
    }
    if (data === undefined && last !== undefined && length <= last.length - this.tailUsed) {
      this.tailUsed += last.write(text, this.tailUsed)
      this.bytes += length
      return total - this.bytes
    }
    data ??= Buffer.from(text)
    this.bytes += data.length
    while (data.length > 0) {
      let tail = this.chunks.at(-1)
      let count = tail === undefined ? 0 : Math.min(data.length, tail.length - this.tailUsed)
      while (count > 0 && count < data.length && continuation(data[count] as number)) count--
      if (tail === undefined || count === 0) {
        if (tail !== undefined) this.chunks[this.chunks.length - 1] = tail.subarray(0, this.tailUsed)
        tail = this.newChunk()
        count = Math.min(data.length, this.chunkBytes)
        while (count < data.length && continuation(data[count] as number)) count--
      }
      data.copy(tail, this.tailUsed, 0, count)
      this.tailUsed += count
      data = data.subarray(count)
    }
    return total - this.bytes
  }

  private newChunk(): Buffer {
    const chunk = Buffer.allocUnsafe(this.chunkBytes)
    this.chunks.push(chunk)
    this.tailUsed = 0
    return chunk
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
    this.plainTail = Math.min(this.bytes, this.plainTail)
    return head.toString()
  }

  /** Release queued data when the terminal stops consuming writes. */
  clear(): void {
    this.chunks.length = 0
    this.plainTail = 0
    this.tailUsed = 0
    this.bytes = 0
  }
}
