/** Optional batch decompression of the complete frames in a current JSONL file. */

import { existsSync } from 'node:fs'
import { createRequire } from 'node:module'
import type { ZstdFrameDecoder, ZstdFrameRange } from './zstd.ts'

// Bound synchronous work between JS cancellation checks. The addon also caps plaintext at 1 MiB.
const MAX_BATCH_BYTES = 1024 * 1024
const BATCH_FRAMES = 512
// Short logs do not reliably amortize loading a native library on first open.
const MIN_LOG_FRAMES = 8 * BATCH_FRAMES

interface FrameBatch {
  bytes: Buffer
  ends: Uint32Array
}

type DecodeBatch = (source: Buffer) => FrameBatch | null

function loadDecoder(): DecodeBatch | null {
  let addon: { decodeFrames?: DecodeBatch } | null | undefined
  try {
    const kernel = '../../../../native/kernel/lib/win32-x64/dsh_kernel_napi.node'
    const specifier = existsSync(new URL(kernel, import.meta.url)) ? kernel : '../native/dsh_session_zstd.node'
    addon = createRequire(import.meta.url)(specifier) as typeof addon
  } catch (_optionalAddonUnavailable) {
    // A missing binary or an unsupported ABI leaves the Node decoder available.
    return null
  }
  return typeof addon?.decodeFrames === 'function' ? addon.decodeFrames : null
}

/** A stale native build must not pass partial or overlapping output to the scanner. */
function decodeBatch(decode: DecodeBatch, source: Buffer, count: number): FrameBatch | undefined {
  let batch: FrameBatch | null
  try {
    batch = decode(source)
  } catch (_nativeCallFailed) {
    // No frames have been consumed. Node can validate the same input independently.
    return undefined
  }
  if (!Buffer.isBuffer(batch?.bytes) || !(batch.ends instanceof Uint32Array)
    || batch.ends.length !== count || batch.ends.at(-1) !== batch.bytes.length) return undefined
  let start = 0
  for (const end of batch.ends) {
    if (end < start) return undefined
    start = end
  }
  return batch
}

/** One backend's optional decoder. A failed module lookup lasts until the backend is remounted. */
export class CurrentFrameReader {
  private native: DecodeBatch | null | undefined

  /**
   * Yield one plaintext view per contiguous, structurally complete frame.
   * Retry a declined batch in Node so earlier row errors precede later checksum failures.
   * A nonempty `FAST_ANYTHING_DISABLE` bypasses the addon even after it loads.
   * @param source - current artifact, possibly ending with a torn frame.
   * @param frames - complete prefix from the structural scan, in file order.
   * @param decoder - caller-owned Node fallback, closed by the caller on early exit.
   * @returns frame views with the same lifetime as the Node decoder's output.
   */
  *decode(
    source: Buffer,
    frames: readonly ZstdFrameRange[],
    decoder: ZstdFrameDecoder,
  ): Generator<Buffer, void, void> {
    let offset = 0
    const eligible = frames.length >= MIN_LOG_FRAMES && !process.env.FAST_ANYTHING_DISABLE
    while (eligible && frames.length - offset >= BATCH_FRAMES) {
      const stop = offset + BATCH_FRAMES
      const { start } = frames[offset] as ZstdFrameRange
      const { end } = frames[stop - 1] as ZstdFrameRange
      if (end - start > MAX_BATCH_BYTES) break
      if (this.native === undefined) this.native = loadDecoder()
      if (this.native === null) break
      const batch = decodeBatch(this.native, source.subarray(start, end), BATCH_FRAMES)
      if (batch === undefined) break
      let begin = 0
      for (const next of batch.ends) {
        yield batch.bytes.subarray(begin, next)
        begin = next
      }
      offset = stop
    }
    if (offset < frames.length) yield* decoder.decode(source, offset === 0 ? frames : frames.slice(offset))
  }
}
