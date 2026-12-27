/** Backpressured local spill collection with one bounded pending write. @module */

import { randomBytes } from 'node:crypto'
import { open, unlink } from 'node:fs/promises'
import type { FileHandle } from 'node:fs/promises'
import { join } from 'node:path'
import type { Readable } from 'node:stream'
import type { SubprocessOutputRead } from '@deepseek-ai/dsh-subprocess'
import type { SpillOptions } from './output.ts'
import { OutputTail } from './output-tail.ts'

/** Detach upstream views before awaiting I/O. Only a fully retired tail can be reused. */
function ownInput(input: Buffer, spare: Buffer | undefined): Buffer {
  if (spare === undefined || spare.length !== input.length) return Buffer.from(input)
  spare.set(input)
  return spare
}

/** Collects one binary stream, borrowing its input only for a bounded copy. */
export class AsyncOutputCollector {
  private readonly tail: OutputTail
  private sink: { handle: FileHandle; path: string } | undefined
  private spillPath: string | undefined
  private disabled = false
  private stopped = false
  private reported = false
  private pending: Promise<void> | undefined
  private ending: Promise<void> | undefined

  /**
   * @param stream - exclusively owned collect-mode binary input.
   * @param maxBytes - retained tail cap.
   * @param label - stream label in the spill name and diagnostics.
   * @param spill - full-stream cap, directory, and failure reporter.
   * @param bufferBytes - maximum bytes pulled and written in one asynchronous step.
   */
  constructor(
    private readonly stream: Readable,
    private readonly maxBytes: number,
    private readonly label: string,
    private readonly spill: SpillOptions,
    private readonly bufferBytes: number,
  ) {
    this.tail = new OutputTail(maxBytes, true)
    stream.on('readable', this.onReadable)
  }

  private readonly onReadable = (): void => {
    if (this.stopped || this.pending !== undefined) return
    const pending = this.consume()
    this.pending = pending
    void pending.then(() => {
      this.pending = undefined
      if (!this.stopped) {
        // EOF may have arrived while the pump was pending, with no bytes left
        // to trigger another read. Clear pending before advancing that EOF.
        this.stream.read(0)
        if (this.stream.readableLength > 0) this.onReadable()
      }
    }, () => {
      this.stopped = true
      this.disabled = true
      this.stream.off('readable', this.onReadable)
      this.stream.destroy()
    })
  }

  private async consume(): Promise<void> {
    let spare: Buffer | undefined
    while (!this.stopped && this.stream.readableLength > 0) {
      const size = Math.min(this.bufferBytes, this.stream.readableLength)
      const chunk = ownInput(this.stream.read(size) as Buffer, spare)
      spare = undefined
      await this.append(chunk)
      spare = this.tail.pushOwned(chunk)
    }
  }

  private async append(chunk: Buffer): Promise<void> {
    if (this.disabled) return
    if (this.tail.totalBytes + chunk.length > this.spill.maxBytes) {
      this.disabled = true
      await this.discard()
      return
    }
    if (this.sink === undefined && this.tail.byteLength + chunk.length <= this.maxBytes) return
    try {
      if (this.sink === undefined) await this.startSpill(chunk)
      else await this.sink.handle.writeFile(chunk)
    } catch (error: unknown) {
      this.disabled = true
      await this.discard({ error })
    }
  }

  private async startSpill(chunk: Buffer): Promise<void> {
    const path = join(this.spill.dir, `dsh-subprocess-${process.pid}-${randomBytes(12).toString('hex')}-${this.label}.log`)
    const handle = await open(path, 'wx', 0o600)
    this.sink = { handle, path }
    for (const prior of this.tail.spillPrefix(this.bufferBytes)) {
      if (this.disabled) return
      await handle.writeFile(prior)
    }
    if (!this.disabled) await handle.writeFile(chunk)
  }

  private report(error: unknown): void {
    if (this.reported) return
    this.reported = true
    try {
      this.spill.onFailure(error, this.label)
    } catch (reporterFailure: unknown) {
      process.stderr.write(`dsh-subprocess-local: spill failure reporter threw: ${String(reporterFailure)}\n`)
    }
  }

  private async discard(primaryFailure?: { error: unknown }): Promise<void> {
    const sink = this.sink
    this.sink = undefined
    let failure = primaryFailure
    if (sink !== undefined) {
      try {
        await sink.handle.close()
      } catch (error: unknown) {
        failure ??= { error }
      }
      try {
        await unlink(sink.path)
      } catch (_spillUnlinkFailed) {
        // The unadvertised residue is bounded by the configured spill cap.
      }
    }
    if (failure !== undefined) this.report(failure.error)
  }

  /**
   * Read retained bytes synchronously; a recovery path appears only after seal.
   * @param fromByte - whole-stream byte coordinate.
   * @returns retained text, cursor, loss marker, and a completed spill path when available.
   */
  readFrom(fromByte: number): SubprocessOutputRead {
    return { ...this.tail.readFrom(fromByte), ...this.spillPath === undefined ? {} : { spillPath: this.spillPath } }
  }

  /**
   * Stop accepting input and join all owned writes and close operations.
   * @param complete - whether the input reached EOF rather than a forced cutoff or failure.
   * @returns one shared completion. Unread bytes or filesystem failures retain the tail and withdraw the path.
   */
  seal(complete: boolean): Promise<void> {
    if (this.ending !== undefined) return this.ending
    this.stopped = true
    this.disabled ||= !complete
    this.stream.off('readable', this.onReadable)
    this.ending = this.finish()
    return this.ending
  }

  private async finish(): Promise<void> {
    try {
      await this.pending
      if (this.disabled || this.stream.readableLength > 0) {
        await this.discard()
        return
      }
      const sink = this.sink
      if (sink === undefined) return
      try {
        await sink.handle.close()
      } catch (error: unknown) {
        this.report(error)
        this.disabled = true
        await this.discard()
        return
      }
      this.sink = undefined
      this.spillPath = sink.path
    } catch (error: unknown) {
      this.disabled = true
      await this.discard()
      throw error
    }
  }
}
