/** Owner-scoped, bounded local file checkpoints with sequential guarded restoration. */
import { AsyncLocalStorage } from 'node:async_hooks'
import { createHash, randomUUID } from 'node:crypto'
import { chmod, link, mkdir, mkdtemp, open, rename, rm } from 'node:fs/promises'
import { dirname, join } from 'node:path'
import type { BigIntStats } from 'node:fs'
import { brandString } from '@deepseek-ai/dsh-brand'
import { FsError, fsErrorFromErrno } from '@deepseek-ai/dsh-fs'
import type { FsCheckpointId, FsCheckpointRollbackReport, FsCheckpointSummary, FsTarget, FsVersion } from '@deepseek-ai/dsh-fs'
import { probe, probeNoFollow, resolveLocalTarget } from './fsio.ts'
import type { PathInfo } from './fsio.ts'
import { createReFsCloneBackend } from './refs-clone.ts'
import { createReFsSecurityBackend } from './refs-security.ts'

/** Opt-in limits for one local provider's in-process checkpoint history. */
export interface CheckpointConfig {
  /** Require an owner-scoped capture for mutations; defaults to false. */
  enabled?: boolean
  /** Maximum original file bytes when block cloning is unavailable; defaults to 16 MiB. */
  maxFileBytes?: number
  /** Maximum logical original bytes in one checkpoint; defaults to 64 MiB. */
  maxTotalBytes?: number
  /** Maximum distinct paths in one checkpoint; defaults to 64. */
  maxFiles?: number
  /** Maximum retained checkpoints across owners; defaults to 8. */
  maxCheckpoints?: number
  /** Checkpoint lifetime in milliseconds; defaults to 30 minutes. */
  ttlMs?: number
}

/** Resolved, positive finite checkpoint limits. */
export type ResolvedCheckpointConfig = Required<CheckpointConfig>

/** Deterministic boundaries for local checkpoint tests and recorded fixtures. */
export interface CheckpointInternals {
  /** Override platform-specific security calls. */
  platform?: NodeJS.Platform
  /** Override generated checkpoint IDs. */
  id?: () => string
  /** Override wall-clock milliseconds. */
  now?: () => number
  /** Override native block cloning; unsupported leaves the destination empty. */
  clone?: (source: string, destination: string, expectedBytes: number,
    signal?: AbortSignal, expectedVersion?: FsVersion) => Promise<'cloned' | 'unsupported'>
  /** Override bounded byte copying into an existing private destination. */
  copy?: (source: string, destination: string, expectedBytes: number,
    signal: AbortSignal | undefined, expectedVersion: FsVersion) => Promise<void>
  /** Observe a completed backup before source-version verification. */
  inspectCapture?: (target: FsTarget) => void | Promise<void>
  /** Observe a restore before the final current-version check. */
  inspectRestore?: (target: FsTarget) => void | Promise<void>
  /** Override deletion of an unreferenced private backup directory. */
  removeBackup?: (directory: string) => Promise<void>
  /** Override reading the source's Windows DACL. */
  readDacl?: (path: string, expectedVersion: FsVersion) => Promise<Uint8Array>
  /** Override protection of a newly created Windows directory. */
  protectDirectory?: (path: string) => Promise<void>
  /** Override application of a retained Windows DACL to a restoration file. */
  restoreDacl?: (path: string, descriptor: Uint8Array) => Promise<void>
}

interface Backup {
  directory: string
  path: string
  version: FsVersion
  /** SHA-256 of the retained bytes, so a same-length rewrite that preserves backup metadata is still detected. */
  digest: string
  original: PathInfo
  security?: Uint8Array
}

interface Entry {
  target: FsTarget
  backup: Backup | undefined
  expected: FsVersion | undefined
  /** SHA-256 of the bytes the capture last published at this path; undefined when the path is expected to be absent. */
  expectedDigest: string | undefined
}

interface Capture {
  id: FsCheckpointId
  owner: object
  createdAt: number
  phase: 'active' | 'closing' | 'closed'
  state: 'ready' | 'unknown'
  entries: Map<string, Entry>
  mutations: Promise<unknown>
  bytes: number
}

/** Published version and SHA-256 hex digest of a file after a mutation, or undefined when deleted. */
export type PublishedFileState = { readonly version: FsVersion; readonly digest: string } | undefined

type PublishedStates = readonly PublishedFileState[]

/**
 * Compute the hex SHA-256 digest of text (encoded as UTF-8) or raw bytes already held in memory.
 * @param data - exact written text or byte payload.
 * @returns hex SHA-256 digest matching a streaming hash of the stored file.
 */
export function contentHash(data: string | Uint8Array): string {
  return createHash('sha256').update(data).digest('hex')
}

/**
 * Resolve opt-in checkpoint defaults and reject invalid retention or byte budgets.
 * @param config - caller configuration before defaults.
 * @returns validated limits used for every capture and restoration.
 */
export function resolveCheckpointConfig(config: CheckpointConfig = {}): ResolvedCheckpointConfig {
  const resolved = { enabled: false, maxFileBytes: 16 * 1024 * 1024, maxTotalBytes: 64 * 1024 * 1024,
    maxFiles: 64, maxCheckpoints: 8, ttlMs: 30 * 60 * 1000, ...config }
  for (const key of ['maxFileBytes', 'maxTotalBytes', 'maxFiles', 'maxCheckpoints', 'ttlMs'] as const) {
    if (!Number.isSafeInteger(resolved[key]) || resolved[key] <= 0) {
      throw new FsError(`fs-local: checkpoints.${key} must be a positive safe integer`, 'FS_CHECKPOINT_LIMIT')
    }
  }
  return resolved
}

function cancelled(signal?: AbortSignal): void {
  if (signal?.aborted) throw new FsError('file checkpoint operation aborted', 'FS_ABORTED')
}

function fingerprint(info: BigIntStats): string {
  return `${info.dev}:${info.ino}:${info.size}:${info.mtimeNs}:${info.ctimeNs}`
}

/**
 * Hash a regular file's bytes without retaining them.
 * @param path - file to read.
 * @param signal - cancellation while reading.
 * @returns hex SHA-256 of the contents.
 */
async function contentDigest(path: string, signal?: AbortSignal): Promise<string> {
  const hash = createHash('sha256')
  const input = await open(path, 'r')
  try {
    const buffer = Buffer.alloc(64 * 1024)
    let position = 0
    for (;;) {
      cancelled(signal)
      const { bytesRead } = await input.read(buffer, 0, buffer.length, position)
      if (bytesRead === 0) return hash.digest('hex')
      hash.update(buffer.subarray(0, bytesRead))
      position += bytesRead
    }
  } finally { await input.close() }
}

async function copyBytes(source: string, destination: string, expectedBytes: number,
  signal: AbortSignal | undefined, expectedVersion: FsVersion): Promise<string> {
  const hash = createHash('sha256')
  const input = await open(source, 'r')
  try {
    const before = await input.stat({ bigint: true })
    if (!before.isFile() || before.size !== BigInt(expectedBytes) || fingerprint(before) !== expectedVersion) {
      throw new FsError(`cannot checkpoint "${source}": file changed during capture`, 'FS_CHECKPOINT_CONFLICT')
    }
    const output = await open(destination, 'r+')
    try {
      // One bounded buffer is retained regardless of the configured file-size budget.
      const buffer = Buffer.alloc(Math.min(expectedBytes + 1, 64 * 1024))
      let position = 0
      while (position < expectedBytes) {
        cancelled(signal)
        const length = Math.min(buffer.length, expectedBytes - position)
        const { bytesRead } = await input.read(buffer, 0, length, position)
        if (bytesRead === 0) throw new FsError(`cannot checkpoint "${source}": file shrank during capture`, 'FS_CHECKPOINT_CONFLICT')
        const slice = buffer.subarray(0, bytesRead)
        hash.update(slice)
        await output.writeFile(slice)
        position += bytesRead
      }
      const extra = await input.read(buffer, 0, 1, expectedBytes)
      if (extra.bytesRead !== 0 || fingerprint(await input.stat({ bigint: true })) !== fingerprint(before)) {
        throw new FsError(`cannot checkpoint "${source}": file changed during capture`, 'FS_CHECKPOINT_CONFLICT')
      }
      await output.sync()
    } finally { await output.close() }
  } finally { await input.close() }
  cancelled(signal)
  return hash.digest('hex')
}

/** Instance-owned checkpoint storage; the provider supplies its mutation locks. */
export class CheckpointStore {
  private readonly scope = new AsyncLocalStorage<Capture>()
  private readonly history = new Map<FsCheckpointId, Capture>()
  private readonly clone = createReFsCloneBackend()
  private readonly security = createReFsSecurityBackend()
  private tail: Promise<unknown> = Promise.resolve()
  private disposed = false

  constructor(readonly config: ResolvedCheckpointConfig, private readonly internals: () => CheckpointInternals) {}

  private now(): number { return this.internals().now?.() ?? Date.now() }

  private enqueue<T>(action: () => Promise<T>): Promise<T> {
    const run = this.tail.then(() => {
      if (this.disposed) throw new FsError('File checkpoint storage is closed.', 'FS_CHECKPOINT_UNAVAILABLE')
      return action()
    })
    this.tail = run.then(() => undefined, () => undefined)
    return run
  }

  private summary(record: Capture): FsCheckpointSummary {
    return { id: record.id, createdAt: record.createdAt, paths: [...record.entries.values()].map(entry => entry.target.displayPath),
      bytes: record.bytes, state: record.state }
  }

  private async remove(directory: string): Promise<void> {
    try {
      await (this.internals().removeBackup ?? (path => rm(path, { recursive: true, force: true })))(directory)
    } catch (_privateBackupCleanupFailure) {
      // Unreferenced owner-private residue cannot change the outcome of an already committed file mutation.
    }
  }

  private async discard(record: Capture): Promise<void> {
    this.history.delete(record.id)
    for (const entry of record.entries.values()) if (entry.backup) await this.remove(entry.backup.directory)
  }

  private async expire(): Promise<void> {
    for (const record of this.history.values()) {
      if (this.now() - record.createdAt >= this.config.ttlMs) await this.discard(record)
    }
  }

  /**
   * Run a capture under the provider-wide queue; nested captures reuse only the same owner.
   * @param owner - live identity that can later list and restore this record.
   * @param action - work that owns the capture scope.
   * @returns the action value and any retained record.
   */
  async capture<T>(owner: object, action: () => Promise<T>): Promise<{ value: T; checkpoint?: FsCheckpointSummary }> {
    if (!this.config.enabled) return { value: await action() }
    const enclosing = this.scope.getStore()
    if (enclosing) {
      if (enclosing.owner !== owner || enclosing.phase !== 'active') {
        throw new FsError('File mutations require the current owner capture scope.', 'FS_CHECKPOINT_REQUIRED')
      }
      return { value: await action() }
    }
    return this.enqueue(async () => {
      await this.expire()
      const record: Capture = { id: brandString<FsCheckpointId>(this.internals().id?.() ?? randomUUID()), owner,
        createdAt: this.now(), phase: 'active', state: 'ready', entries: new Map(), mutations: Promise.resolve(), bytes: 0 }
      let value: T
      try { value = await this.scope.run(record, action) } finally {
        record.phase = 'closing'
        await record.mutations
        record.phase = 'closed'
        for (const [key, entry] of record.entries) {
          if (record.state === 'ready' && entry.expected === entry.backup?.original.version
            && entry.expectedDigest === entry.backup?.digest) {
            record.entries.delete(key)
            if (entry.backup) { record.bytes -= entry.backup.original.size; await this.remove(entry.backup.directory) }
          }
        }
        if (record.entries.size > 0) {
          for (const oldest of this.history.values()) {
            if (this.history.size < this.config.maxCheckpoints) break
            await this.discard(oldest)
          }
          this.history.set(record.id, record)
        }
      }
      return record.entries.size > 0 ? { value, checkpoint: this.summary(record) } : { value }
    })
  }

  /**
   * Protect an admitted mutation inside the provider's existing target locks.
   * @param targets - canonical paths affected by the operation.
   * @param locked - acquires and releases the provider's ordered target locks.
   * @param action - checks the observed versions and awaits backup immediately before its first file change.
   * @param published - authoritative versions returned by the successful operation.
   * @param signal - cancellation while capturing originals.
   * @returns the unchanged provider mutation result.
   */
  mutation<T>(targets: readonly FsTarget[], locked: (action: () => Promise<T>) => Promise<T>,
    action: (originals: readonly (PathInfo | null)[] | undefined, backup?: () => Promise<void>) => Promise<T>,
    published: (value: T, before: PublishedStates) => PublishedStates, signal?: AbortSignal): Promise<T> {
    if (!this.config.enabled) return locked(() => action(undefined))
    const record = this.scope.getStore()
    if (!record || record.phase !== 'active' || this.disposed) {
      return Promise.reject(new FsError('File mutations require captureChanges with a live owner.', 'FS_CHECKPOINT_REQUIRED'))
    }
    const run = record.mutations.then(() => locked(async () => {
      cancelled(signal)
      if (record.state === 'unknown') throw new FsError('A previous mutation has an unknown result; re-read the files before continuing.', 'FS_CHECKPOINT_CONFLICT')
      const originals: { target: FsTarget; original: PathInfo | null }[] = []
      for (const target of targets) {
        const original = await this.current(target)
        const existing = record.entries.get(target.targetKey)
        if (existing && !await this.matches(original, existing.expected, existing.expectedDigest, target.targetKey)) {
          throw new FsError(`cannot modify "${target.displayPath}": file changed outside this capture`, 'FS_CHECKPOINT_CONFLICT')
        }
        originals.push({ target, original })
      }
      const entries: Entry[] = []
      const backup = async () => {
        for (const { target, original } of originals) {
          entries.push(await this.prepare(record, target, original, signal))
        }
        for (const entry of entries) {
          if ((await probe(entry.target.targetKey))?.version !== entry.expected) {
            throw new FsError(`cannot modify "${entry.target.displayPath}": file changed after its checkpoint was captured`, 'FS_CHECKPOINT_CONFLICT')
          }
        }
        cancelled(signal)
      }
      try {
        const value = await action(originals.map(file => file.original), backup)
        if (entries.length > 0) {
          const before: PublishedStates = entries.map(entry => entry.expected !== undefined && entry.expectedDigest !== undefined
            ? { version: entry.expected, digest: entry.expectedDigest }
            : undefined)
          const states = published(value, before)
          for (const [index, entry] of entries.entries()) {
            const state = states[index]
            entry.expected = state?.version
            entry.expectedDigest = state?.digest
          }
        }
        return value
      } catch (error) {
        for (const entry of entries) {
          try {
            if (!await this.matches(await probe(entry.target.targetKey), entry.expected, entry.expectedDigest, entry.target.targetKey)) {
              record.state = 'unknown'
            }
          } catch (_failedMutationInspection) {
            record.state = 'unknown'
          }
        }
        throw error
      }
    }))
    record.mutations = run.then(() => undefined, () => undefined)
    return run
  }

  private async current(target: FsTarget): Promise<PathInfo | null> {
    const fresh = await resolveLocalTarget(dirname(target.targetKey), target.targetKey)
    const noFollow = await probeNoFollow(target.targetKey)
    if (fresh.targetKey !== target.targetKey || (noFollow && noFollow.type !== 'file')) {
      throw new FsError(`cannot checkpoint "${target.displayPath}": target identity changed or is not a regular file`, 'FS_CHECKPOINT_CONFLICT')
    }
    return probe(target.targetKey)
  }

  private async privateFile(parent: string): Promise<{ directory: string; path: string }> {
    const directory = await mkdtemp(join(parent, '.dsh-checkpoint-'))
    try {
      await chmod(directory, 0o700)
      if ((this.internals().platform ?? process.platform) === 'win32') {
        await (this.internals().protectDirectory ?? (path => this.security.protectDirectory(path)))(directory)
      }
      const path = join(directory, 'contents')
      const handle = await open(path, 'wx', 0o600)
      await handle.close()
      return { directory, path }
    } catch (error) { await this.remove(directory); throw error }
  }

  private async copy(
    source: string, destination: string, size: number, version: FsVersion, signal?: AbortSignal,
  ): Promise<string | undefined> {
    cancelled(signal)
    const clone = this.internals().clone
    const strategy = clone ? await clone(source, destination, size, signal, version)
      : (this.internals().platform ?? process.platform) === 'win32'
        ? await this.clone.clone(source, destination, size, signal, version) : 'unsupported'
    let digest: string | undefined
    if (strategy === 'unsupported') {
      if (size > this.config.maxFileBytes) throw new FsError(`cannot checkpoint "${source}": ordinary copy exceeds checkpoints.maxFileBytes`, 'FS_CHECKPOINT_LIMIT')
      const customCopy = this.internals().copy
      if (customCopy) await customCopy(source, destination, size, signal, version)
      else digest = await copyBytes(source, destination, size, signal, version)
    }
    cancelled(signal)
    return digest
  }

  private async prepare(record: Capture, target: FsTarget, original: PathInfo | null, signal?: AbortSignal): Promise<Entry> {
    const existing = record.entries.get(target.targetKey)
    if (existing) return existing
    if (record.entries.size >= this.config.maxFiles || (original && original.size > this.config.maxTotalBytes - record.bytes)) {
      throw new FsError('File checkpoint exceeds its file-count or total-byte budget.', 'FS_CHECKPOINT_LIMIT')
    }
    const entry: Entry = {
      target: { ...target }, expected: original?.version, backup: undefined, expectedDigest: undefined,
    }
    if (original) {
      let temporary: { directory: string; path: string } | undefined
      try {
        const security = (this.internals().platform ?? process.platform) === 'win32'
          ? await (this.internals().readDacl ?? ((path, version) => this.security.readDacl(path, version)))(
            target.targetKey, original.version,
          ) : undefined
        temporary = await this.privateFile(dirname(target.targetKey))
        const copiedDigest = await this.copy(target.targetKey, temporary.path, original.size, original.version, signal)
        await this.internals().inspectCapture?.(target)
        if ((await this.current(target))?.version !== original.version) {
          throw new FsError(`cannot checkpoint "${target.displayPath}": file changed during capture`, 'FS_CHECKPOINT_CONFLICT')
        }
        const backup = await probe(temporary.path)
        if (!backup || backup.type !== 'file' || backup.size !== original.size) {
          throw new FsError(`cannot checkpoint "${target.displayPath}": backup size differs from the original`, 'FS_IO_ERROR')
        }
        const digest = copiedDigest ?? await contentDigest(temporary.path, signal)
        entry.expectedDigest = digest
        entry.backup = {
          ...temporary, version: backup.version, digest, original,
          ...(security === undefined ? {} : { security }),
        }
        record.bytes += original.size
      } catch (error) {
        if (temporary) await this.remove(temporary.directory)
        throw error instanceof FsError ? error : fsErrorFromErrno('checkpoint', target.displayPath, error)
      }
    }
    record.entries.set(target.targetKey, entry)
    return entry
  }

  /**
   * List the exact owner's non-expired history.
   * @param owner - live capture owner.
   * @returns fresh summaries in reverse capture order.
   */
  async list(owner: object): Promise<FsCheckpointSummary[]> {
    if (!this.config.enabled) return []
    const summaries = () => [...this.history.values()]
      .filter(record => record.owner === owner && this.now() - record.createdAt < this.config.ttlMs)
      .reverse().map(record => this.summary(record))
    if (this.scope.getStore()?.phase === 'active') return summaries()
    return this.enqueue(async () => { await this.expire(); return summaries() })
  }

  private record(owner: object, id: FsCheckpointId): Capture {
    const record = this.history.get(id)
    if (!record || record.owner !== owner) throw new FsError('File checkpoint was not found for this owner.', 'FS_CHECKPOINT_NOT_FOUND')
    return record
  }

  /**
   * Restore one owner's record while holding the provider-wide queue and all target locks.
   * @param owner - live capture owner.
   * @param id - retained checkpoint identity.
   * @param locked - provider's ordered multi-target lock.
   * @param authorize - current sandbox authorization for every original target.
   * @param signal - cancellation before or between committed file restorations.
   * @returns a completed or truthful partial restoration report.
   */
  rollback(owner: object, id: FsCheckpointId,
    locked: (targets: readonly FsTarget[], action: () => Promise<FsCheckpointRollbackReport>) => Promise<FsCheckpointRollbackReport>,
    authorize: (targets: readonly FsTarget[]) => Promise<void>, signal?: AbortSignal): Promise<FsCheckpointRollbackReport> {
    if (!this.config.enabled) return Promise.reject(new FsError('File checkpoints are not enabled.', 'FS_CHECKPOINT_UNAVAILABLE'))
    if (this.scope.getStore()) return Promise.reject(new FsError('Finish the active capture before restoring a checkpoint.', 'FS_CHECKPOINT_CONFLICT'))
    return this.enqueue(async () => {
      cancelled(signal)
      await this.expire()
      const record = this.record(owner, id)
      if (record.state === 'unknown') throw new FsError('The checkpoint contains an unknown mutation outcome; inspect the files before manual recovery.', 'FS_CHECKPOINT_CONFLICT')
      const entries = [...record.entries.values()]
      const targets = entries.map(entry => entry.target)
      await authorize(targets)
      return locked(targets, async () => {
        for (const entry of entries) { cancelled(signal); await this.check(entry) }
        const restoredPaths: string[] = []
        for (const entry of entries) {
          try {
            await this.internals().inspectRestore?.(entry.target)
            cancelled(signal)
            await this.restore(entry, signal)
            restoredPaths.push(entry.target.displayPath)
            record.entries.delete(entry.target.targetKey)
            if (entry.backup) { record.bytes -= entry.backup.original.size; await this.remove(entry.backup.directory) }
          } catch (error) {
            const failure = error instanceof FsError ? error : fsErrorFromErrno('restore checkpoint', entry.target.displayPath, error)
            if (!(failure instanceof FsError)) throw failure
            return { status: 'partial', restoredPaths, failure: { path: entry.target.displayPath, code: failure.code, message: failure.message } }
          }
        }
        this.history.delete(id)
        return { status: 'completed', restoredPaths }
      })
    })
  }

  /**
   * Compare an observed file with the state a capture expects. Metadata is checked first; when it
   * matches, the content digest is compared too, because a same-length rewrite can preserve device,
   * inode, size, mtime, and ctime on filesystems with coarse timestamps or restored mtimes.
   */
  private async matches(current: PathInfo | null, expected: FsVersion | undefined,
    digest: string | undefined, path: string, knownDigest?: string): Promise<boolean> {
    if (current?.version !== expected) return false
    if (current === null || expected === undefined) return true
    return (knownDigest ?? await contentDigest(path)) === digest
  }

  private async check(entry: Entry, backupDigest?: string): Promise<void> {
    if (!await this.matches(await this.current(entry.target), entry.expected, entry.expectedDigest, entry.target.targetKey)) {
      throw new FsError(`cannot restore "${entry.target.displayPath}": file changed since capture`, 'FS_CHECKPOINT_CONFLICT')
    }
    if (entry.backup && !await this.matches(
      await probe(entry.backup.path), entry.backup.version, entry.backup.digest, entry.backup.path, backupDigest,
    )) {
      throw new FsError(`cannot restore "${entry.target.displayPath}": retained backup changed`, 'FS_CHECKPOINT_CONFLICT')
    }
  }

  private async restore(entry: Entry, signal?: AbortSignal): Promise<void> {
    if (!entry.backup) {
      await this.check(entry)
      await rm(entry.target.targetKey)
      return
    }
    const backup = entry.backup
    await mkdir(dirname(entry.target.targetKey), { recursive: true })
    const temporary = await this.privateFile(dirname(entry.target.targetKey))
    try {
      const copiedDigest = await this.copy(backup.path, temporary.path, backup.original.size, backup.version, signal)
      await chmod(temporary.path, backup.original.mode)
      if (backup.security) {
        await (this.internals().restoreDacl ?? ((path, descriptor) => this.security.restoreDacl(path, descriptor)))(
          temporary.path, backup.security,
        )
      }
      cancelled(signal)
      await this.check(entry, copiedDigest)
      if (entry.expected === undefined) await link(temporary.path, entry.target.targetKey)
      else await rename(temporary.path, entry.target.targetKey)
    } finally { await this.remove(temporary.directory) }
  }

  /**
   * Stop accepting captures, await admitted work, and remove retained private backups.
   * @returns once owned operations settle and cleanup has been attempted.
   */
  async dispose(): Promise<void> {
    this.disposed = true
    await this.tail
    for (const record of this.history.values()) await this.discard(record)
    this.scope.disable()
  }
}
