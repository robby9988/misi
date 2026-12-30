/**
 * `LocalSpillStore`: the host-filesystem implementation of the
 * `@deepseek-ai/dsh-spill` storage seam. Persists oversized text to a
 * private, session-scoped file (see `./store.ts` for the traversal-safe naming
 * and exclusive owner-only write) and returns a path locator plus local
 * read/grep retrieval guidance. After activation it runs one best-effort
 * startup sweep that reclaims spill files older than `cleanupPeriodDays`.
 *
 * @module @deepseek-ai/dsh-spill-local
 */

import { Context } from '@deepseek-ai/cordis'
import { resolve } from 'node:path'
import { tmpdir } from 'node:os'
import z from '@deepseek-ai/schemastery'
import { type SpillLocator, SpillStore } from '@deepseek-ai/dsh-spill'
import { brandString } from '@deepseek-ai/dsh-brand'
import { resolveHostRuntimeMemoryBudgets } from '@deepseek-ai/dsh-memory-profile'
import type { SaveTextSpill, SpillRef } from '@deepseek-ai/dsh-spill'
import { gatherSweepRoots, sweepSpillRoots } from './cleanup.ts'
import type { SweepRoot, WarnFn } from './cleanup.ts'
import { privateRoot, saveTextFile } from './store.ts'

export { discoverDefaultRoots, sweepSpillRoots } from './cleanup.ts'
export type { SweepOptions, SweepRoot, WarnFn } from './cleanup.ts'
export { DEFAULT_ROOT_PREFIX, encodeSegment, isErrno, privateRoot, saveTextFile, sessionDir } from './store.ts'
export type { SavedText, SaveTextOptions } from './store.ts'

/** Milliseconds in one day — converts the `cleanupPeriodDays` config to the sweep cutoff. */
const MS_PER_DAY = 24 * 60 * 60 * 1000

/** Plugin config (all optional — `static Config` supplies the defaults). */
export interface Config {
  /**
   * Root directory for spill files. Omitted uses a lazily-created private
   * (0700) per-process directory under the OS temp dir — the safe default for
   * a local deployment. Set it to keep spill files under a known location.
   */
  root?: string
  /**
   * Age in days after which a spill file is eligible for the one-shot startup
   * cleanup sweep. Defaults to `30`; `0` disables age-based cleanup. Files whose
   * `mtime` is strictly older than the cutoff are deleted and emptied
   * directories are pruned; fresh files, symlinks, and unrelated entries are
   * left untouched. On POSIX, cleanup skips roots and session directories that
   * another local user could modify or replace. Retention is deliberate — a
   * resumed or forked session may still reference an older locator until it
   * ages out.
   */
  cleanupPeriodDays?: number
  /**
   * Maximum cumulative bytes across spill directories before oldest spill files
   * are pruned; `0` disables byte-quota pruning. Omission defaults from the host
   * memory profile (`256 / 512 / 1024 MiB`).
   */
  maxTotalBytes?: number
}

/** The shape after schemastery and memory-profile resolution applied the defaults. */
type ResolvedConfig = Required<Omit<Config, 'root'>> & Pick<Config, 'root'>

/**
 * Local-filesystem spill backend. Files land under `<root>/session-<hash>/…`
 * with unpredictable names, an exclusive owner-only (0600) write, and a private
 * (0700) root — a spilled tool result must not be readable by other local users
 * or redirectable via a planted symlink.
 *
 * After activation it launches ONE best-effort cleanup sweep (see
 * {@link cleanupPeriodDays} and {@link maxTotalBytes}) that reclaims expired or
 * over-quota spill files without delaying service availability; post-write quota
 * enforcement runs asynchronously in the background when cumulative writes reach
 * a fraction of the quota, and disposal awaits every in-flight sweep to quiescence.
 */
export class LocalSpillStore extends SpillStore {
  static Config: z<Config> = z.object({
    root: z.string(),
    cleanupPeriodDays: z.number().step(1).min(0).default(30),
    maxTotalBytes: z.number().step(1).min(0),
  })

  /** Resolved absolute spill root (config `root`, else the private default), fixed at construction. */
  readonly root: string

  /** Validated config with resolved `cleanupPeriodDays` and `maxTotalBytes` defaults. */
  readonly config: ResolvedConfig

  /**
   * The in-flight (or settled) startup cleanup sweep. Held so disposal can await
   * it; `undefined` when both age cleanup and byte-quota pruning are disabled.
   */
  private cleanup: Promise<void> | undefined
  /** Background singleflight quota sweep triggered periodically after writes. */
  private quotaSweep: Promise<void> | undefined
  private bytesSinceQuotaSweep = 0
  private quotaRescanNeeded = false
  private disposed = false

  constructor(ctx: Context, config: Config) {
    super(ctx)
    const maxTotalBytes = config.maxTotalBytes ?? resolveHostRuntimeMemoryBudgets().spillMaxTotalBytes
    if (!Number.isSafeInteger(maxTotalBytes) || maxTotalBytes < 0) {
      throw new Error('spill-local: maxTotalBytes must be a non-negative safe integer')
    }
    this.config = {
      ...config,
      cleanupPeriodDays: config.cleanupPeriodDays ?? 30,
      maxTotalBytes,
    }
    this.root = config.root !== undefined ? resolve(config.root) : privateRoot()

    // One best-effort startup sweep, owned by the fiber. The generator body runs
    // at activation but does NOT await the sweep — it launches it and yields an
    // async disposer that awaits both startup and post-write sweeps to quiescence.
    ctx.effect(function* (this: LocalSpillStore) {
      if (this.config.cleanupPeriodDays > 0 || this.config.maxTotalBytes > 0) {
        const warn: WarnFn = (message) => { this.ctx.logger.warn(message) }
        this.cleanup = this.runCleanup(warn)
      }
      yield async () => {
        this.disposed = true
        await Promise.all([this.cleanup, this.quotaSweep])
      }
    }.bind(this), 'spill-local cleanup sweep')
  }

  /**
   * Run one cleanup pass: gather the roots to sweep (see {@link gatherRoots})
   * and apply configured age expiration and cumulative byte quota. Best-effort —
   * {@link sweepSpillRoots} contains every filesystem failure, so this never
   * rejects and cannot fail activation or a concurrent spill write.
   *
   * @param warn - sink for a contained filesystem failure.
   * @returns Resolves when the sweep finishes (never rejects).
   */
  private async runCleanup(warn: WarnFn): Promise<void> {
    const cutoffMs = this.config.cleanupPeriodDays > 0
      ? Date.now() - this.config.cleanupPeriodDays * MS_PER_DAY
      : Number.NEGATIVE_INFINITY
    const roots = await this.gatherRoots(warn)
    await sweepSpillRoots({ roots, cutoffMs, maxTotalBytes: this.config.maxTotalBytes, warn })
  }

  /** Read mutable rescan/disposal flags through a method so awaits do not narrow them to literals. */
  private shouldRescanQuota(): boolean {
    return this.quotaRescanNeeded && !this.disposed
  }

  /** Trigger a non-blocking singleflight quota sweep after writes cross the sampling threshold. */
  private scheduleQuotaSweep(): void {
    if (this.disposed || this.config.maxTotalBytes === 0) return
    if (this.quotaSweep !== undefined) {
      this.quotaRescanNeeded = true
      return
    }
    const warn: WarnFn = (message) => { this.ctx.logger.warn(message) }
    const run = (async () => {
      await this.cleanup
      do {
        this.quotaRescanNeeded = false
        if (this.disposed) return
        await this.runCleanup(warn)
      } while (this.shouldRescanQuota())
    })().finally(() => {
      if (this.quotaSweep === run) this.quotaSweep = undefined
    })
    this.quotaSweep = run
  }

  /**
   * The roots the startup sweep covers: each discovered prior-default
   * `dsh-spill-*` temp root (see {@link discoverDefaultRoots}), pruned when
   * emptied, plus the active/configured root, which is never itself pruned while
   * the live process may write into it. Empty session directories are pruned in
   * every root. Filesystem identity de-duplicates aliases before the active root
   * overrides a discovered match as non-prunable. A test overrides this to
   * inject an isolated root set — and, being the sweep's one async gather point,
   * to hold the sweep open across a disposal for the quiescence check; it is a
   * test seam, not a deployment knob.
   *
   * @param warn - sink for a contained discovery failure.
   * @returns The roots to sweep, each flagged for prune-when-empty.
   */
  protected async gatherRoots(warn: WarnFn): Promise<SweepRoot[]> {
    return gatherSweepRoots(this.root, warn, this.defaultRootsBase())
  }

  /**
   * The directory scanned for prior default `dsh-spill-*` roots — the OS tmpdir,
   * where {@link privateRoot} creates them (accumulation only happens there). A
   * test overrides this to point discovery at an isolated fixture instead of the
   * real tmpdir; it is a test seam, not a deployment knob.
   *
   * @returns The base directory to scan for default spill roots.
   */
  protected defaultRootsBase(): string {
    return tmpdir()
  }

  async saveText(input: SaveTextSpill): Promise<SpillRef> {
    const saved = await saveTextFile({
      root: this.root,
      sessionId: input.owner.sessionId,
      suggestedName: input.suggestedName,
      content: input.content,
    })
    if (this.config.maxTotalBytes > 0 && !this.disposed) {
      this.bytesSinceQuotaSweep += saved.bytes
      const threshold = Math.max(1, Math.floor(this.config.maxTotalBytes / 4))
      if (this.bytesSinceQuotaSweep >= threshold) {
        this.bytesSinceQuotaSweep = 0
        this.scheduleQuotaSweep()
      }
    }
    return {
      locator: brandString<SpillLocator>(saved.path),
      bytes: saved.bytes,
      retrievalHint: 'Use read with offset/limit, or grep this path to search within it.',
    }
  }
}

export default LocalSpillStore
