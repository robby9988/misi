/**
 * Target-scoped filesystem watches and `fs/observed` invalidations for `changes`.
 * Each generation sends `ready` after watcher initialization, then reads current
 * target metadata for matching queued and live invalidations.
 */

import type { Context } from '@deepseek-ai/cordis'
import { Deque } from '@deepseek-ai/dsh-util-values'
import { RemoteError } from '@deepseek-ai/dsh-typert-protocol'
import type { FsObservation, FsTarget } from '@deepseek-ai/dsh-fs'
import { workspaceDescent } from './descent.ts'
import type { WorkspaceFileWatchFrame } from './types.ts'

/** One target invalidation, optionally carrying its instrumented observation. */
type Observed = readonly [target: FsTarget, observation?: FsObservation]

/** Default burst coalescing window for change-feed invalidations. */
export const DEFAULT_COALESCE_WINDOW_MS = 50

/** Default maximum queued invalidations retained per change stream before collapsing into a refresh. */
export const DEFAULT_MAX_PENDING_CHANGES = 4096

/** Coalescing and queue-bounding options for {@link WorkspaceChangeFeed}. */
export interface WorkspaceChangeFeedOptions {
  /** Coalescing window in milliseconds for burst invalidations; `0` disables coalescing. */
  readonly coalesceWindowMs: number
  /** Maximum queued invalidations retained per change stream before collapsing excess into one refresh. */
  readonly maxPendingChanges: number
}

/** Owns target watches, instrumented observations, and every open `changes` generation. */
export class WorkspaceChangeFeed {
  private readonly followers = new Set<ChangeFollower>()
  private readonly options: WorkspaceChangeFeedOptions

  /**
   * @param ctx - Host context carrying the filesystem the observations come from.
   * @param options - burst coalescing window and per-stream pending queue cap.
   */
  constructor(
    private readonly ctx: Context,
    options: WorkspaceChangeFeedOptions = {
      coalesceWindowMs: DEFAULT_COALESCE_WINDOW_MS,
      maxPendingChanges: DEFAULT_MAX_PENDING_CHANGES,
    },
  ) {
    this.options = options
    ctx.on('fs/observed', (target, observation) => {
      for (const follower of this.followers) follower.push([target, observation])
    })
    ctx.effect(() => async () => {
      const followers = [...this.followers]
      await Promise.all(followers.map(follower => follower.close()))
      this.followers.clear()
    }, 'workspace-files.changes')
  }

  /**
   * Open one target watch. A directory target resolves inside `workspaceRoot`,
   * or the backend's unresolved spelling of its path descends from that root by child names.
   * @param workspaceRoot - the session's workspace root path.
   * @param path - target path, resolved relative to the workspace root; Host metadata determines its type.
   * @param signal - generation cancellation.
   * @returns `ready` after watching starts, then current metadata for target invalidations.
   */
  async *follow(workspaceRoot: string, path: string, signal: AbortSignal): AsyncIterable<WorkspaceFileWatchFrame> {
    signal.throwIfAborted()
    // Instrumented observations remain queued while the target resolves.
    const follower = new ChangeFollower(this.options, () => {
      signal.removeEventListener('abort', cancel)
      this.followers.delete(follower)
    })
    signal = AbortSignal.any([signal, follower.controller.signal])
    const aborted = (): boolean => signal.aborted
    const cancel = (): void => {
      void follower.close().catch((error: unknown) => { this.ctx.logger.error(error) })
    }
    signal.addEventListener('abort', cancel, { once: true })
    this.followers.add(follower)
    let unwatch: (() => Promise<void>) | undefined
    try {
      // Setup shares cancellation, so a late resolution cannot acquire a watcher.
      const root = await this.ctx.fs.resolve(workspaceRoot, { signal }).catch((error: unknown) => {
        if (aborted()) return undefined
        throw error
      })
      if (root === undefined || aborted() || follower.isClosed) return
      const target = await this.ctx.fs.resolve(path, { cwd: workspaceRoot, signal }).catch((error: unknown) => {
        if (aborted()) return undefined
        throw error
      })
      if (target === undefined || aborted()) return
      follower.bind(target)
      const stat = async () => {
        const info = await this.ctx.fs.stat(target, signal).catch((error: unknown) => {
          if (aborted()) return undefined
          throw error
        })
        if (info?.type === 'directory' && !this.ctx.fs.contains(root, target) && workspaceDescent(root.displayPath, target.displayPath) === undefined) {
          throw new RemoteError('workspace-file/outside-workspace', 'Directory is outside the workspace', { path })
        }
        return info
      }
      await stat()
      if (aborted()) return
      try {
        unwatch = await this.ctx.fs.watch(target, (error) => {
          if (error !== undefined) follower.fail(error)
          else if (!follower.isClosed) follower.push([target])
        }, signal)
        if (follower.error !== undefined) throw follower.error
      } catch (error) {
        if (aborted() && follower.error === undefined) return
        const failure = follower.error ?? error
        throw new RemoteError('workspace-file/watch-unsupported',
          failure instanceof Error ? failure.message : String(failure), { path })
      }
      follower.initialized.resolve(unwatch)
      if (aborted()) return
      yield { kind: 'ready' }
      for await (const _observed of follower.read()) {
        const info = await stat()
        if (aborted()) return
        const absolutePath = this.ctx.fs.processPath(target)
        yield {
          kind: 'change',
          change: info !== undefined
            ? { absolutePath, version: info.version }
            : { absolutePath, absent: true },
        }
      }
    } finally {
      follower.initialized.resolve(unwatch)
      await follower.close()
    }
  }
}

/** One generation's bounded, optionally coalescing invalidation queue. */
class ChangeFollower {
  readonly controller = new AbortController()
  readonly initialized = Promise.withResolvers<(() => Promise<void>) | undefined>()
  error: Error | undefined
  private readonly queue = new Deque<Observed>()
  private readonly pendingByKey = new Map<string, Observed>()
  private boundTarget: FsTarget | undefined
  private pendingBound: Observed | undefined
  private flushReady = false
  private flushTimer: NodeJS.Timeout | undefined
  private overflowed = false
  private wake: (() => void) | undefined
  private closed = false
  private closing: Promise<void> | undefined

  constructor(
    private readonly options: WorkspaceChangeFeedOptions,
    private readonly release: () => void,
  ) {}

  /** Whether this generation has stopped accepting invalidations. */
  get isClosed(): boolean {
    return this.closed
  }

  /** Lock this follower to its resolved target, dropping unrelated pre-resolution observations. */
  bind(target: FsTarget): void {
    this.boundTarget = target
    const key = target.targetKey
    if (this.options.coalesceWindowMs > 0) {
      const matched = this.pendingByKey.get(key)
      this.pendingByKey.clear()
      if (matched !== undefined || this.overflowed) {
        this.overflowed = false
        this.pendingBound = matched ?? [target]
        this.flushReady = true
      }
      return
    }
    const retained: Observed[] = []
    for (let entry = this.queue.popFront(); entry !== undefined; entry = this.queue.popFront()) {
      if (entry[0].targetKey === key) retained.push(entry)
    }
    for (const entry of retained) this.queue.pushBack(entry)
  }

  push(observed: Observed): void {
    if (this.closed) return
    const key = observed[0].targetKey
    if (this.boundTarget !== undefined && key !== this.boundTarget.targetKey) return
    if (this.options.coalesceWindowMs > 0) {
      if (this.boundTarget === undefined) {
        if (this.pendingByKey.has(key) || this.pendingByKey.size < this.options.maxPendingChanges) {
          this.pendingByKey.set(key, observed)
        } else {
          this.overflowed = true
        }
        return
      }
      this.pendingBound = observed
      if (!this.flushReady && this.flushTimer === undefined) {
        this.flushTimer = setTimeout(() => {
          this.flushTimer = undefined
          this.flushReady = true
          this.wake?.()
        }, this.options.coalesceWindowMs)
      }
      return
    }
    if (this.queue.size < this.options.maxPendingChanges) {
      this.queue.pushBack(observed)
    } else {
      this.overflowed = true
    }
    this.wake?.()
  }

  close(): Promise<void> {
    if (this.closing !== undefined) return this.closing
    this.closed = true
    if (this.flushTimer !== undefined) {
      clearTimeout(this.flushTimer)
      this.flushTimer = undefined
    }
    this.pendingByKey.clear()
    this.pendingBound = undefined
    this.flushReady = false
    this.queue.clear()
    this.overflowed = false
    this.closing = this.initialized.promise.then(unwatch => unwatch?.()).finally(this.release)
    this.controller.abort()
    this.wake?.()
    return this.closing
  }

  fail(error: Error): void {
    this.error = error
    this.controller.abort()
  }

  /** Drain until closed or aborted; anything still queued then is dropped with the generation. */
  async *read(): AsyncIterable<Observed> {
    while (!this.closed) {
      if (this.options.coalesceWindowMs > 0) {
        if (this.flushReady && this.pendingBound !== undefined) {
          const observed = this.pendingBound
          this.pendingBound = undefined
          this.flushReady = false
          yield observed
          continue
        }
      } else {
        const observed = this.queue.popFront()
        if (observed !== undefined) {
          yield observed
          continue
        }
        if (this.overflowed && this.boundTarget !== undefined) {
          this.overflowed = false
          yield [this.boundTarget]
          continue
        }
      }
      await new Promise<void>((resolve) => { this.wake = resolve })
      this.wake = undefined
    }
    if (this.error !== undefined) throw this.error
  }
}
