/**
 * Concrete session-query service with SQLite FTS5 over the live-preferred corpus.
 *
 * @module @deepseek-ai/dsh-session-query-sqlite
 */

import { createHash, randomUUID, type Hash } from 'node:crypto'
import { SESSION_FORMAT_VERSION, SessionLogOffset, SessionSeq } from '@deepseek-ai/dsh-session/types'
import type { DatabaseSync, SQLOutputValue, StatementSync } from 'node:sqlite'
import { Context, Service, type Fiber } from '@deepseek-ai/cordis'
import { brandString } from '@deepseek-ai/dsh-brand'
import {
  parseMemoryTier,
  readHostMemoryInput,
  resolveMemoryProfile,
  type MemoryTier,
} from '@deepseek-ai/dsh-memory-profile'
import z from '@deepseek-ai/schemastery'
import {
  isAppendSurfaceEvent,
  type Session,
  type SessionEvent,
  type SessionHeader,
  type SessionId,
  type SessionLogOffset as SessionLogOffsetType,
  type SessionOrigin,
} from '@deepseek-ai/dsh-session'
import type SessionPersistence from '@deepseek-ai/dsh-session-persistence'
import type {
  SessionPersistenceRevision,
  SessionPersistenceSnapshot,
} from '@deepseek-ai/dsh-session-persistence'
import SessionQueryEngine, {
  SESSION_QUERY_DEFAULT_PERSISTED_INSPECT_CONCURRENCY,
  SESSION_QUERY_DEFAULT_PREPARED_SESSION_CACHE_SIZE,
  SESSION_QUERY_READ_WINDOW_MAX,
  SessionQueryError,
  assertSessionHeadersCompatible,
  buildSessionEventSearchDocuments,
  defaultPreparedSessionCacheMaxBytes,
  extractSessionEventText,
  readColdSessionLog,
} from '@deepseek-ai/dsh-session-query'
import type {
  Config as SessionQueryConfig,
  SessionEventSearchDocument,
  SessionEventSearchHit,
  SessionEventSearchPage,
  SessionEventSearchRequest,
  SessionSearchExecContext,
  SessionSearchHit,
  SessionSearchCursor as SessionSearchCursorValue,
  SessionSearchPage,
  SessionSearchRequest,
} from '@deepseek-ai/dsh-session-query'
import {
  type JournalMode,
  openSearchDatabase,
} from './schema.ts'
import {
  type NormalizedEventRequest,
  type NormalizedSessionRequest,
  FTS_HIGHLIGHT_END,
  FTS_HIGHLIGHT_START,
  assertFts5OuterPredicateCount,
  assertPortableBindingCount,
  buildEventWhere,
  buildSessionWhere,
  countCodePoints,
  makeSnippet,
  normalizeEventRequest,
  normalizeSessionRequest,
  quoteFtsData,
  requestFingerprint,
  sanitizeFtsText,
  SQLITE_MAX_PAGE_LIMIT,
} from './query.ts'

export {
  SESSION_QUERY_SQLITE_APPLICATION_ID,
  SESSION_QUERY_SQLITE_SCHEMA_VERSION,
  type JournalMode,
  type SearchDatabaseOptions,
} from './schema.ts'

/** Boot-context slot for a launcher-owned absolute path to this process's derived query index. */
export const SESSION_QUERY_SQLITE_PATH_KEY = 'launcherSessionQueryPath'

declare module '@deepseek-ai/cordis' {
  interface Context {
    /** Launcher-owned absolute path to this process's disposable derived query index. */
    launcherSessionQueryPath?: string
  }
}

/** Default result page size. */
export const SESSION_QUERY_SQLITE_DEFAULT_LIMIT = 20
/** Maximum accepted result page size. */
export const SESSION_QUERY_SQLITE_MAX_LIMIT = 100
/** Default maximum snippet length in Unicode code points. */
export const SESSION_QUERY_SQLITE_SNIPPET_CHARS = 240

// Default number of persisted sessions committed per streaming SQLite batch transaction.
const DEFAULT_INDEX_BATCH_SIZE = 16
// Largest accepted `PRAGMA cache_size = -N` KiB setting (1 GiB).
const MAX_SQLITE_CACHE_SIZE_KIB = 1_048_576
const SQLITE_CACHE_SIZE_KIB_BY_TIER: Readonly<Record<MemoryTier, number>> = {
  low: 8_000,
  balanced: 16_000,
  high: 32_000,
}

// One transient source change gets a retry; repeated churn fails rather than monopolizing the queue.
const STABLE_OBSERVATION_ATTEMPTS = 2

/** SQLite module/handle opening phase; `never` disables full-text search entirely. */
export type OpenAt = 'startup' | 'first-search' | 'never'

/** Combined session-query configuration backed by SQLite full-text search. */
export interface Config extends SessionQueryConfig {
  /**
   * Dedicated derived-index path; `:memory:` is supported for ephemeral
   * indexes. Missing directories and database files are created owner-only on
   * POSIX filesystems; existing modes are preserved.
   */
  path: string
  /**
   * Open the SQLite module and handle at service activation or the first
   * search, or `never` to disable full-text search: the inherited exact
   * reads, filters, and traces stay available, while `searchSessions` and
   * `searchEvents` fail with `SESSION_QUERY_SEARCH_DISABLED` and SQLite is
   * never imported or opened. Defaults to `startup`.
   */
  openAt?: OpenAt
  /** SQLite journal mode. Defaults to `wal`. */
  journalMode?: JournalMode
  /** Page size when a request omits `limit`. At most `Number.MAX_SAFE_INTEGER - 1`; defaults to 20. */
  defaultLimit?: number
  /** Largest accepted page size. At most `Number.MAX_SAFE_INTEGER - 1`; defaults to 100. */
  maxLimit?: number
  /** Maximum snippet length in Unicode code points. Defaults to 240. */
  snippetChars?: number
  /** Maximum concurrent persisted-log reads during reconciliation and inherited batch reads. Defaults to 4. */
  persistedReadConcurrency?: number
  /** Maximum persisted sessions committed per streaming SQLite batch transaction. Defaults to 16. */
  indexBatchSize?: number
  /**
   * Optional SQLite page cache ceiling in KiB (`PRAGMA cache_size = -N`).
   * Defaults to a host memory-profile budget (`low`: 8000, `balanced`: 16000, `high`: 32000).
   */
  sqliteCacheSizeKib?: number
  /** Maximum cold prepared-Session observations the inherited reader retains for reuse. Defaults to 5. */
  preparedSessionCacheSize?: number
  /**
   * Maximum estimated retained bytes across cold prepared-Session observations
   * held for reuse (`0` disables retaining unpinned entries).
   */
  preparedSessionCacheMaxBytes?: number
}

interface ResolvedConfig {
  path: string
  openAt: OpenAt
  journalMode: JournalMode
  defaultLimit: number
  maxLimit: number
  snippetChars: number
  readWindowMax: number
  persistedReadConcurrency: number
  indexBatchSize: number
  sqliteCacheSizeKib: number
  preparedSessionCacheSize: number
  preparedSessionCacheMaxBytes: number
}

interface ObservedPersistedContent {
  header: SessionHeader
  inheritedEventCount: SessionLogOffsetType
  documents: SessionEventSearchDocument[]
}

interface PendingPersistedEntry {
  readonly content: ObservedPersistedContent
  readonly revision: SessionPersistenceRevision
}

interface ObservedPersistedSession {
  header: SessionHeader
  revision: SessionPersistenceRevision
}

interface LiveSessionCache {
  seq: SessionLogOffsetType
  readonly inheritedEventCount: SessionLogOffsetType
  contentGeneration: number
  readonly hash: Hash
  fingerprint: string
  deltaFromSeq: SessionLogOffsetType
  deltaDocuments: SessionEventSearchDocument[]
}

interface ObservedLiveSession {
  readonly session: Session
  readonly header: SessionHeader
  readonly inheritedEventCount: SessionLogOffsetType
  readonly seq: SessionLogOffsetType
  readonly contentGeneration: number
  readonly fingerprint: string
  readonly deltaFromSeq: SessionLogOffsetType
  readonly deltaDocuments: SessionEventSearchDocument[]
}

interface IndexedLiveState {
  readonly session: Session
  readonly seq: SessionLogOffsetType
  readonly contentGeneration: number
}

interface PersistenceBinding {
  readonly identity: symbol
  readonly service?: SessionPersistence
}

interface Observation {
  persistenceBinding: PersistenceBinding
  persisted: Map<SessionId, ObservedPersistedSession>
  pendingPersisted: PendingPersistedEntry[]
  live: Map<SessionId, ObservedLiveSession>
}

interface IndexedPersistedRow {
  id: string
  revision: string
  generation: number
}

interface IndexedLiveRow {
  id: string
  fingerprint: string
  persisted: number
  generation: number
}

interface SessionHeaderRow {
  session_id: string
  version: number
  created_at: number
  cwd: string | null
  parent_session: string | null
  seed_length: number | null
  origin: SessionOrigin | null
  delegation_depth: number | null
  agent_preset: string | null
}

interface RankedRow extends SessionHeaderRow {
  doc_rowid: number
  live: number
  persisted: number
  seq: number
  type: string
  time: number
  surface: string
  match_count: number
  document_length: number
}

interface CursorPayload {
  version: 1
  instance: string
  scope: 'sessions' | 'events'
  fingerprint: string
  generation: string
  offset: number
}

interface PreparedStatements {
  readonly selectGlobalGeneration: StatementSync
  readonly updateGlobalGeneration: StatementSync
  readonly selectPersistedSessions: StatementSync
  readonly selectLiveSessions: StatementSync
  readonly deletePersistedDocs: StatementSync
  readonly deletePersistedSession: StatementSync
  readonly insertPersistedSession: StatementSync
  readonly insertPersistedDoc: StatementSync
  readonly deleteLiveDocs: StatementSync
  readonly deleteLiveSession: StatementSync
  readonly insertLiveSession: StatementSync
  readonly updateLiveSessionMeta: StatementSync
  readonly insertLiveDoc: StatementSync
  readonly selectLiveTarget: StatementSync
  readonly selectPersistedTarget: StatementSync
  readonly highlightPersistedDoc: StatementSync
  readonly highlightLiveDoc: StatementSync
}

type SqlRow = Record<string, SQLOutputValue>

/** Concrete SQLite owner of the combined `ctx.sessionQuery` service. */
export class SqliteSessionQueryEngine extends SessionQueryEngine {
  static override inject = ['sessions', 'sessionProjections']

  static Config: z<Config> = z.object({
    path: z.string().required(),
    openAt: z.union(['startup', 'first-search', 'never'] as const).default('startup'),
    journalMode: z.union(['wal', 'delete', 'truncate', 'persist'] as const).default('wal'),
    defaultLimit: z.number().step(1).min(1).max(SQLITE_MAX_PAGE_LIMIT).default(SESSION_QUERY_SQLITE_DEFAULT_LIMIT),
    maxLimit: z.number().step(1).min(1).max(SQLITE_MAX_PAGE_LIMIT).default(SESSION_QUERY_SQLITE_MAX_LIMIT),
    snippetChars: z.number().step(1).min(1).default(SESSION_QUERY_SQLITE_SNIPPET_CHARS),
    readWindowMax: z.number().step(1).min(0).default(SESSION_QUERY_READ_WINDOW_MAX),
    persistedReadConcurrency: z.number()
      .step(1)
      .min(1)
      .max(Number.MAX_SAFE_INTEGER)
      .default(SESSION_QUERY_DEFAULT_PERSISTED_INSPECT_CONCURRENCY),
    indexBatchSize: z.number()
      .step(1)
      .min(1)
      .max(Number.MAX_SAFE_INTEGER)
      .default(DEFAULT_INDEX_BATCH_SIZE),
    sqliteCacheSizeKib: z.number()
      .step(1)
      .min(1)
      .max(MAX_SQLITE_CACHE_SIZE_KIB),
    preparedSessionCacheSize: z.number()
      .step(1)
      .min(1)
      .max(Number.MAX_SAFE_INTEGER)
      .default(SESSION_QUERY_DEFAULT_PREPARED_SESSION_CACHE_SIZE),
    preparedSessionCacheMaxBytes: z.number()
      .step(1)
      .min(0)
      .max(Number.MAX_SAFE_INTEGER),
  })

  /** Validated and defaulted backend configuration. */
  readonly config: ResolvedConfig

  private readonly _instance = randomUUID()
  private readonly _liveObservations = new WeakMap<Session, LiveSessionCache>()
  private readonly _indexedLiveState = new Map<SessionId, IndexedLiveState>()
  private _ready: Promise<void> | undefined
  private _db: DatabaseSync | undefined
  private _stmts: PreparedStatements | undefined
  private _persistenceBinding: PersistenceBinding = { identity: Symbol() }
  private _lastPersistenceIdentity: symbol | undefined
  private _indexedPersistenceIdentity: symbol | undefined
  private _persistenceEpoch = 0
  private _globalGeneration = 0
  private _localGeneration = 0
  private _tail: Promise<void> = Promise.resolve()
  private _closed = false
  private _closePromise: Promise<void> | undefined
  private readonly _optionalPersistenceFiber: Fiber

  constructor(ctx: Context, config: Config) {
    // The assignment expression resolves before the base constructor can
    // register `ctx.sessionQuery`; keep that same validated value afterward.
    super(ctx, config = resolveConfig(config))
    this.config = config as ResolvedConfig
    this._optionalPersistenceFiber = ctx.inject(['sessionPersistence'], (childCtx: Context) => {
      const service = childCtx.sessionPersistence
      const binding = { identity: Symbol(), service }
      this._persistenceBinding = binding
      childCtx.effect(() => () => {
        /* v8 ignore next -- a stale optional-service disposer cannot clear a replacement */
        if (this._persistenceBinding !== binding) return
        this._persistenceBinding = { identity: Symbol() }
      }, 'sessionQuerySqlite.persistenceBinding')
    })
    ctx.effect(() => {
      return () => this._optionalPersistenceFiber.dispose()
    }, 'sessionQuerySqlite.optionalPersistence')
    ctx.effect(() => async () => this.close(), 'sessionQuerySqlite.close')
  }

  /** Open eagerly only when activation owns the configured readiness boundary. */
  protected override async [Service.init](): Promise<void> {
    await super[Service.init]()
    if (this.config.openAt === 'startup') await this._ensureReady(undefined)
  }

  override async searchSessions(
    request: SessionSearchRequest,
    exec?: SessionSearchExecContext,
  ): Promise<SessionSearchPage<SessionSearchHit>> {
    this._assertSearchEnabled()
    const normalized = normalizeSessionRequest(request, this.config)
    const signal = exec?.signal
    return this._serialized(signal, async () => {
      await this._ensureReady(signal)
      const persistenceBinding = await this._reconcile(signal)
      assertNotAborted(signal)
      const generation = String(this._globalGeneration)
      const fingerprint = requestFingerprint(normalized)
      const offset = normalized.cursor === undefined
        ? 0
        : decodeCursor(normalized.cursor, this._instance, 'sessions', fingerprint, generation)
      const ftsExpression = quoteFtsData(normalized.query)
      const rows = this._querySessions(normalized, offset, ftsExpression, persistenceBinding)
      return page(rows, normalized.limit, row => this._sessionHit(row, ftsExpression), cursorOffset => encodeCursor({
        version: 1,
        instance: this._instance,
        scope: 'sessions',
        fingerprint,
        generation,
        offset: cursorOffset,
      }), offset)
    })
  }

  override async searchEvents(
    request: SessionEventSearchRequest,
    exec?: SessionSearchExecContext,
  ): Promise<SessionEventSearchPage> {
    this._assertSearchEnabled()
    const normalized = normalizeEventRequest(request, this.config)
    const signal = exec?.signal
    return this._serialized(signal, async () => {
      await this._ensureReady(signal)
      const persistenceBinding = await this._reconcile(signal)
      assertNotAborted(signal)
      const target = this._targetObservation(normalized.sessionId, persistenceBinding)
      const fingerprint = requestFingerprint(normalized)
      const offset = normalized.cursor === undefined
        ? 0
        : decodeCursor(normalized.cursor, this._instance, 'events', fingerprint, target.generation)
      const ftsExpression = quoteFtsData(normalized.query)
      const rows = this._queryEvents(normalized, offset, ftsExpression, target.source, persistenceBinding)
      return {
        session: target.header,
        ...page(rows, normalized.limit, row => this._eventHit(row, ftsExpression), cursorOffset => encodeCursor({
          version: 1,
          instance: this._instance,
          scope: 'events',
          fingerprint,
          generation: target.generation,
          offset: cursorOffset,
        }), offset),
      }
    })
  }

  /** Close the database after every accepted operation reaches quiescence. */
  close(): Promise<void> {
    this._closePromise ??= this._close()
    return this._closePromise
  }

  /**
   * Refuse full-text calls under `openAt: 'never'` before any request
   * normalization or SQLite work, so a disabled deployment never imports
   * node:sqlite, opens the index, or observes sources.
   */
  private _assertSearchEnabled(): void {
    if (this.config.openAt !== 'never') return
    throw new SessionQueryError(
      'session search is disabled: this deployment configures the session-query index with openAt "never"',
      'SESSION_QUERY_SEARCH_DISABLED',
    )
  }

  private async _close(): Promise<void> {
    this._closed = true
    await this._tail
    if (this._ready !== undefined) {
      try {
        await this._ready
      } catch (_openFailed) {
        // Opening already closed a partially-created handle; disposal only waits.
      }
    }
    this._stmts = undefined
    this._indexedLiveState.clear()
    this._db?.close()
    this._db = undefined
  }

  private async _open(): Promise<void> {
    const db = await openSearchDatabase(this.config.path, this.config.journalMode, {
      cacheSizeKib: this.config.sqliteCacheSizeKib,
    })
    this._db = db
    this._stmts = prepareStatements(db)
    const state = this._stmts.selectGlobalGeneration.get() as { global_generation: number }
    this._globalGeneration = state.global_generation
    this._localGeneration = state.global_generation
  }

  private async _ensureReady(signal: AbortSignal | undefined): Promise<void> {
    this._ready ??= this._open()
    try {
      await waitWithAbort(this._ready, signal)
    } catch (error: unknown) {
      if (isAbort(error)) throw error
      throw new SessionQueryError(
        `session-search SQLite index failed to open: ${errorMessage(error)}`,
        'SESSION_QUERY_INDEX_FAILED',
        { cause: error },
      )
    }
  }

  private async _serialized<T>(signal: AbortSignal | undefined, operation: () => Promise<T>): Promise<T> {
    if (this._isClosed()) throw indexClosed()
    let release!: () => void
    const gate = new Promise<void>((resolve) => { release = resolve })
    const prior = this._tail
    this._tail = prior.then(() => gate)
    try {
      await waitWithAbort(prior, signal)
    } catch (error: unknown) {
      release()
      throw error
    }
    if (this._isClosed()) {
      release()
      throw indexClosed()
    }
    try {
      assertNotAborted(signal)
      return await operation()
    } finally {
      release()
    }
  }

  private async _reconcile(signal: AbortSignal | undefined): Promise<PersistenceBinding> {
    assertNotAborted(signal)
    const db = this._requireDb()
    const stmts = this._requireStmts()
    const persistedMainGeneration = this._mainGeneration() + 1
    const batchState = { committedCount: 0, bumpedGlobalGeneration: false }

    const commitPersistedBatch = (
      batch: readonly PendingPersistedEntry[],
      persistenceIdentity: symbol,
    ): void => {
      this._runTransaction(db, () => {
        for (const { content, revision } of batch) {
          this._replacePersistedSession(content, revision, persistedMainGeneration)
        }
        stmts.updateGlobalGeneration.run(persistedMainGeneration)
      })
      this._indexedPersistenceIdentity = persistenceIdentity
      batchState.committedCount += batch.length
      if (!batchState.bumpedGlobalGeneration) {
        this._globalGeneration += 1
        batchState.bumpedGlobalGeneration = true
      }
    }

    const observation = await this._observeStable(signal, commitPersistedBatch)
    assertNotAborted(signal)
    const persistedRows = readIndexedPersistedRows(stmts.selectPersistedSessions)
    const liveRows = readIndexedLiveRows(stmts.selectLiveSessions)
    const liveById = new Map(liveRows.map(row => [row.id as SessionId, row]))
    const persistentChanges = observation.persistenceBinding.service === undefined
      ? []
      : observation.pendingPersisted
    const persistentDeletes = observation.persistenceBinding.service === undefined
      ? []
      : persistedRows.filter(row => !observation.persisted.has(row.id as SessionId))
    const liveChanges = [...observation.live.values()].filter((entry) => {
      const indexed = liveById.get(entry.header.id)
      const persisted = observation.persisted.has(entry.header.id) ? 1 : 0
      return indexed?.fingerprint !== entry.fingerprint || indexed.persisted !== persisted
    })
    const liveDeletes = liveRows.filter(row => !observation.live.has(row.id as SessionId))
    const pointerChanged = this._lastPersistenceIdentity !== undefined
      && this._lastPersistenceIdentity !== observation.persistenceBinding.identity
    const hasFinalWrites = persistentChanges.length > 0
      || persistentDeletes.length > 0
      || liveChanges.length > 0
      || liveDeletes.length > 0
    const persistedTouched = batchState.committedCount > 0
      || persistentChanges.length > 0
      || persistentDeletes.length > 0

    const nextMainGeneration = persistedTouched ? persistedMainGeneration : this._mainGeneration()
    let nextLocalGeneration = this._localGeneration
    const liveReplacements = liveChanges.map((entry) => {
      nextLocalGeneration = Math.max(nextLocalGeneration, nextMainGeneration) + 1
      return {
        entry,
        generation: nextLocalGeneration,
        persisted: observation.persisted.has(entry.header.id),
      }
    })

    if (hasFinalWrites) {
      this._runTransaction(db, () => {
        for (const row of persistentDeletes) this._deleteSession('persisted', row.id as SessionId)
        for (const { content, revision } of persistentChanges) {
          this._replacePersistedSession(content, revision, nextMainGeneration)
        }
        if (persistentChanges.length > 0 || persistentDeletes.length > 0) {
          stmts.updateGlobalGeneration.run(nextMainGeneration)
        }
        for (const row of liveDeletes) this._deleteSession('live', row.id as SessionId)
        for (const { entry, generation, persisted } of liveReplacements) {
          this._applyLiveSessionUpdate(entry, generation, persisted)
        }
      })
      for (const row of liveDeletes) this._indexedLiveState.delete(row.id as SessionId)
      for (const { entry } of liveReplacements) {
        this._indexedLiveState.set(entry.header.id, {
          session: entry.session,
          seq: entry.seq,
          contentGeneration: entry.contentGeneration,
        })
        const cached = this._liveObservations.get(entry.session)
        /* v8 ignore else -- _observeLive populates the cache for every observed live Session */
        if (cached !== undefined) {
          cached.deltaFromSeq = entry.seq
          cached.deltaDocuments = []
        }
      }
      batchState.committedCount += persistentChanges.length
    }

    if (batchState.committedCount >= this.config.indexBatchSize) {
      db.exec('PRAGMA shrink_memory')
    }
    if ((hasFinalWrites || pointerChanged || batchState.committedCount > 0) && !batchState.bumpedGlobalGeneration) {
      this._globalGeneration += 1
    }
    if (pointerChanged) this._persistenceEpoch += 1
    this._localGeneration = nextLocalGeneration
    this._lastPersistenceIdentity = observation.persistenceBinding.identity
    if (observation.persistenceBinding.service !== undefined) {
      this._indexedPersistenceIdentity = observation.persistenceBinding.identity
    }
    return observation.persistenceBinding
  }

  private _runTransaction(db: DatabaseSync, work: () => void): void {
    let began = false
    try {
      db.exec('BEGIN IMMEDIATE')
      began = true
      work()
      db.exec('COMMIT')
    } catch (error: unknown) {
      /* v8 ignore next -- a BEGIN failure has no transaction to roll back; the common wrapper still reports it. */
      if (began) {
        /* v8 ignore next 5 -- ROLLBACK failure requires a SQLite double fault; the original failure remains actionable. */
        try {
          db.exec('ROLLBACK')
        } catch (_rollbackFailed) {
          // The original SQLite failure remains the actionable cause.
        }
      }
      throw new SessionQueryError(
        `session-search reconciliation failed: ${errorMessage(error)}`,
        'SESSION_QUERY_INDEX_FAILED',
        { cause: error },
      )
    }
  }

  private async _observeStable(
    signal: AbortSignal | undefined,
    commitPersistedBatch: (batch: readonly PendingPersistedEntry[], persistenceIdentity: symbol) => void,
  ): Promise<Observation> {
    const stmts = this._requireStmts()
    for (let attempt = 0; attempt < STABLE_OBSERVATION_ATTEMPTS; attempt += 1) {
      assertNotAborted(signal)
      const persistenceBinding = this._persistenceBinding
      const persistence = persistenceBinding.service
      const initiallyLive = new Set(this.ctx.sessions.list().map(session => session.id))
      let persisted = new Map<SessionId, ObservedPersistedSession>()
      const pendingPersisted: PendingPersistedEntry[] = []
      if (persistence !== undefined) {
        try {
          const indexed = new Map(
            readIndexedPersistedRows(stmts.selectPersistedSessions).map(row => [row.id as SessionId, row]),
          )
          const canReuseIndexed = (
            this._lastPersistenceIdentity === undefined
            || this._lastPersistenceIdentity === persistenceBinding.identity
          ) && (
            this._indexedPersistenceIdentity === undefined
            || this._indexedPersistenceIdentity === persistenceBinding.identity
          )
          const listOptions = signal === undefined ? undefined : { signal }
          const before = await persistence.list(listOptions)
          assertNotAborted(signal)
          persisted = materializePersistenceSnapshots(before)
          const hasRemovals = [...indexed.keys()].some(id => !persisted.has(id))
          const toRead: ObservedPersistedSession[] = []
          for (const entry of persisted.values()) {
            if (canReuseIndexed && indexed.get(entry.header.id)?.revision === entry.revision) continue
            // Skip work already shadowed by a live owner. The cold read is
            // non-mutating (interrupted turns are balanced in memory only), so
            // an owner attaching after this check cannot cause side effects;
            // the live-membership retry below makes the returned observation
            // live-preferred.
            if (initiallyLive.has(entry.header.id) || this.ctx.sessions.get(entry.header.id) !== undefined) continue
            toRead.push(entry)
          }
          if (toRead.length > 0) {
            await this._readPersistedBatchStream(
              persistence,
              persistenceBinding,
              toRead,
              initiallyLive,
              pendingPersisted,
              commitPersistedBatch,
              signal,
            )
          }
          assertNotAborted(signal)
          if (this._persistenceBinding !== persistenceBinding) continue
          // Only re-list persistence when async log reads or persisted removals occurred;
          // when nothing changed between `before` and now, `before` is already the latest snapshot.
          if (toRead.length > 0 || hasRemovals) {
            const afterSnapshots = await persistence.list(listOptions)
            assertNotAborted(signal)
            const after = materializePersistenceSnapshots(afterSnapshots)
            if (!samePersistenceSnapshots(persisted, after)) continue
            if (this._persistenceBinding !== persistenceBinding) continue
          }
        } catch (error: unknown) {
          if (isAbort(error) || signal?.aborted) {
            throw new SessionQueryError('session-search aborted', 'SESSION_QUERY_ABORTED', {
              cause: error,
            })
          }
          if (this._persistenceBinding !== persistenceBinding) continue
          if (error instanceof SessionQueryError) throw error
          throw new SessionQueryError(
            `session-search persistence observation failed: ${errorMessage(error)}`,
            'SESSION_QUERY_PERSISTENCE_FAILED',
            { cause: error },
          )
        }
      }
      const live = new Map<SessionId, ObservedLiveSession>()
      for (const session of this.ctx.sessions.list()) {
        const observed = this._observeLive(session)
        const durable = persisted.get(session.id)
        if (durable !== undefined) assertSessionHeadersCompatible(observed.header, durable.header)
        live.set(session.id, observed)
      }
      if (!sameSessionIds(initiallyLive, live)) continue
      return { persistenceBinding, persisted, pendingPersisted, live }
    }
    throw new SessionQueryError(
      'session-search persistence observation did not stabilize after one retry',
      'SESSION_QUERY_PERSISTENCE_FAILED',
    )
  }

  private async _readPersistedBatchStream(
    persistence: SessionPersistence,
    persistenceBinding: PersistenceBinding,
    toRead: readonly ObservedPersistedSession[],
    initiallyLive: ReadonlySet<SessionId>,
    pendingPersisted: PendingPersistedEntry[],
    commitPersistedBatch: (batch: readonly PendingPersistedEntry[], persistenceIdentity: symbol) => void,
    signal: AbortSignal | undefined,
  ): Promise<void> {
    const streamState: { cursor: number; failed: boolean; firstError: unknown } = {
      cursor: 0,
      failed: false,
      firstError: undefined,
    }
    const hasFailed = (): boolean => streamState.failed
    const batchSize = this.config.indexBatchSize
    const worker = async (): Promise<void> => {
      for (;;) {
        if (
          hasFailed()
          || signal?.aborted
          || (streamState.cursor > 0 && this._persistenceBinding !== persistenceBinding)
        ) return
        const index = streamState.cursor
        if (index >= toRead.length) return
        streamState.cursor += 1
        const entry = toRead[index] as ObservedPersistedSession
        if (initiallyLive.has(entry.header.id) || this.ctx.sessions.get(entry.header.id) !== undefined) continue
        try {
          assertNotAborted(signal)
          const loaded = await readColdSessionLog(persistence, entry.header.id, signal)
          assertNotAborted(signal)
          if (hasFailed() || this._persistenceBinding !== persistenceBinding) return
          if (this.ctx.sessions.get(entry.header.id) !== undefined) continue
          assertSessionHeadersCompatible(entry.header, loaded.header)
          pendingPersisted.push({
            content: {
              header: structuredClone(loaded.header),
              inheritedEventCount: loaded.inheritedEventCount,
              documents: buildSessionEventSearchDocuments(loaded.header.id, loaded.events),
            },
            revision: entry.revision,
          })
          if (pendingPersisted.length >= batchSize) {
            const batch = pendingPersisted.splice(0)
            commitPersistedBatch(batch, persistenceBinding.identity)
          }
        } catch (error: unknown) {
          if (!hasFailed()) {
            streamState.failed = true
            streamState.firstError = error
          }
          return
        }
      }
    }
    const workerCount = Math.min(this.config.persistedReadConcurrency, toRead.length)
    await Promise.all(Array.from({ length: workerCount }, () => worker()))
    if (hasFailed()) {
      pendingPersisted.length = 0
      throw streamState.firstError
    }
  }

  private _observeLive(session: Session): ObservedLiveSession {
    const { seq, inheritedEventCount, header } = session
    const contentGeneration = session.surface.contentGeneration
    const cached = this._liveObservations.get(session)
    if (
      cached !== undefined
      && cached.seq === seq
      && cached.inheritedEventCount === inheritedEventCount
      && cached.contentGeneration === contentGeneration
    ) {
      return {
        session,
        header,
        inheritedEventCount,
        seq,
        contentGeneration,
        fingerprint: cached.fingerprint,
        deltaFromSeq: cached.deltaFromSeq,
        deltaDocuments: cached.deltaDocuments,
      }
    }

    if (
      cached !== undefined
      && cached.inheritedEventCount === inheritedEventCount
      && cached.contentGeneration === contentGeneration
      && seq > cached.seq
    ) {
      // Pure tail append: hash and extract only newly appended events `[prevSeq, seq)`.
      const prevSeq = cached.seq
      // oxlint-disable-next-line typescript/no-deprecated -- Existing Session history read; migration deferred.
      const appended = session.snapshotEvents(prevSeq, seq)
      for (const event of appended) cached.hash.update(JSON.stringify(event)).update('\n')
      const fingerprint = cached.hash.copy().digest('base64url')
      const appendedDocs = buildAppendedLiveDocuments(header.id, appended)
      const indexed = this._indexedLiveState.get(header.id)
      let deltaFromSeq: SessionLogOffsetType = prevSeq
      let deltaDocuments: SessionEventSearchDocument[] = appendedDocs
      if (
        indexed?.session === session
        && indexed.contentGeneration === contentGeneration
        && cached.deltaFromSeq === indexed.seq
        && prevSeq > indexed.seq
      ) {
        deltaFromSeq = cached.deltaFromSeq
        deltaDocuments = [...cached.deltaDocuments, ...appendedDocs]
      }
      cached.seq = seq
      cached.fingerprint = fingerprint
      cached.deltaFromSeq = deltaFromSeq
      cached.deltaDocuments = deltaDocuments
      return {
        session,
        header,
        inheritedEventCount,
        seq,
        contentGeneration,
        fingerprint,
        deltaFromSeq,
        deltaDocuments,
      }
    }

    // First observation or surface rewrite (`contentGeneration` changed): full fold and hash.
    // oxlint-disable-next-line typescript/no-deprecated -- Existing Session history read; migration deferred.
    const events = session.snapshotEvents()
    const hash = createHash('sha256').update(JSON.stringify(header)).update('\n')
      .update(JSON.stringify(inheritedEventCount)).update('\n')
    for (const event of events) hash.update(JSON.stringify(event)).update('\n')
    const fingerprint = hash.copy().digest('base64url')
    const documents = buildSessionEventSearchDocuments(header.id, events)
    const entry: LiveSessionCache = {
      seq,
      inheritedEventCount,
      contentGeneration,
      hash,
      fingerprint,
      deltaFromSeq: SessionLogOffset(0),
      deltaDocuments: documents,
    }
    this._liveObservations.set(session, entry)
    return {
      session,
      header,
      inheritedEventCount,
      seq,
      contentGeneration,
      fingerprint,
      deltaFromSeq: entry.deltaFromSeq,
      deltaDocuments: documents,
    }
  }

  private _mainGeneration(): number {
    const row = this._requireStmts().selectGlobalGeneration.get() as { global_generation: number }
    return row.global_generation
  }

  private _deleteSession(source: 'persisted' | 'live', id: SessionId): void {
    const stmts = this._requireStmts()
    if (source === 'persisted') {
      stmts.deletePersistedDocs.run(id)
      stmts.deletePersistedSession.run(id)
    } else {
      stmts.deleteLiveDocs.run(id)
      stmts.deleteLiveSession.run(id)
    }
  }

  private _replacePersistedSession(
    entry: ObservedPersistedContent,
    revision: SessionPersistenceRevision,
    generation: number,
  ): void {
    this._deleteSession('persisted', entry.header.id)
    const stmts = this._requireStmts()
    stmts.insertPersistedSession.run(
      ...headerBindings(entry.header, entry.inheritedEventCount),
      revision,
      generation,
    )
    insertDocuments(stmts.insertPersistedDoc, entry.documents)
  }

  private _applyLiveSessionUpdate(entry: ObservedLiveSession, generation: number, persisted: boolean): void {
    const stmts = this._requireStmts()
    const prev = this._indexedLiveState.get(entry.header.id)
    if (
      prev !== undefined
      && prev.session === entry.session
      && prev.contentGeneration === entry.contentGeneration
      && entry.seq >= prev.seq
    ) {
      if (entry.seq > prev.seq) {
        const docs = entry.deltaFromSeq === prev.seq
          ? entry.deltaDocuments
          // oxlint-disable-next-line typescript/no-deprecated -- Existing Session history read; migration deferred.
          : buildAppendedLiveDocuments(entry.header.id, entry.session.snapshotEvents(prev.seq, entry.seq))
        insertDocuments(stmts.insertLiveDoc, docs)
      }
      stmts.updateLiveSessionMeta.run(
        entry.fingerprint,
        persisted ? 1 : 0,
        generation,
        entry.header.id,
      )
      return
    }
    const docs = entry.deltaFromSeq === 0
      ? entry.deltaDocuments
      // oxlint-disable-next-line typescript/no-deprecated -- Existing Session history read; migration deferred.
      : buildSessionEventSearchDocuments(entry.header.id, entry.session.snapshotEvents())
    this._replaceLiveSession(entry, docs, generation, persisted)
  }

  private _replaceLiveSession(
    entry: ObservedLiveSession,
    documents: readonly SessionEventSearchDocument[],
    generation: number,
    persisted: boolean,
  ): void {
    this._deleteSession('live', entry.header.id)
    const stmts = this._requireStmts()
    stmts.insertLiveSession.run(
      ...headerBindings(entry.header, entry.inheritedEventCount),
      entry.fingerprint,
      persisted ? 1 : 0,
      generation,
    )
    insertDocuments(stmts.insertLiveDoc, documents)
  }

  private _querySessions(
    request: NormalizedSessionRequest,
    offset: number,
    ftsExpression: string,
    persistenceBinding: PersistenceBinding,
  ): RankedRow[] {
    const selected = selectedDocumentsSql()
    const sessionWhere = buildSessionWhere(request.sessionFilters)
    const eventWhere = buildEventWhere(request.eventFilters)
    assertFts5OuterPredicateCount(sessionWhere.predicateCount + eventWhere.predicateCount)
    const where = [sessionWhere.sql, eventWhere.sql].filter(Boolean).join(' AND ')
    const bindings = [
      ...selectedDocumentsParams(ftsExpression, persistenceBinding.service !== undefined),
      ...sessionWhere.params,
      ...eventWhere.params,
      request.limit + 1,
      offset,
    ]
    assertPortableBindingCount(bindings.length)
    const raw = this._requireDb().prepare(`
      ${selected.sql},
      filtered AS (
        SELECT * FROM matched ${where.length === 0 ? '' : `WHERE ${where}`}
      ),
      ranked AS (
        SELECT *, ROW_NUMBER() OVER (
          PARTITION BY session_id
          ORDER BY match_count DESC, document_length ASC, time DESC, seq DESC
        ) AS event_rank
        FROM filtered
      )
      SELECT * FROM ranked
      WHERE event_rank = 1
      ORDER BY match_count DESC, document_length ASC, time DESC, session_id ASC, seq DESC
      LIMIT ? OFFSET ?
    `).all(...bindings) as SqlRow[]
    return readRankedRows(raw)
  }

  private _queryEvents(
    request: NormalizedEventRequest,
    offset: number,
    ftsExpression: string,
    targetSource: 'live' | 'persisted',
    persistenceBinding: PersistenceBinding,
  ): RankedRow[] {
    const eventWhere = buildEventWhere(request.filters)
    assertFts5OuterPredicateCount(1 + eventWhere.predicateCount)
    const where = eventWhere.sql.length === 0 ? '' : `WHERE ${eventWhere.sql}`
    const visible = persistenceBinding.service !== undefined ? 1 : 0
    const matchedSql = targetSource === 'live'
      ? `WITH matched AS (
          SELECT
            ld.rowid AS doc_rowid,
            ld.session_id AS session_id,
            ls.version AS version,
            ls.created_at AS created_at,
            ls.cwd AS cwd,
            ls.parent_session AS parent_session,
            ls.seed_length AS seed_length,
            ls.origin AS origin,
            ls.delegation_depth AS delegation_depth,
            ls.agent_preset AS agent_preset,
            1 AS live,
            CASE WHEN ? = 1 THEN ls.persisted ELSE 0 END AS persisted,
            CAST(ld.seq AS INTEGER) AS seq,
            ld.type AS type,
            CAST(ld.time AS INTEGER) AS time,
            ld.surface AS surface,
            CAST(ld.codepoint_length AS INTEGER) AS document_length,
            length(highlight(live_docs, 0, ?, '')) - CAST(ld.codepoint_length AS INTEGER) AS match_count
          FROM temp.live_docs AS ld
          JOIN temp.live_sessions AS ls ON ls.id = ld.session_id
          WHERE live_docs MATCH ?
            AND ld.session_id = ?
        )`
      : `WITH matched AS (
          SELECT
            pd.rowid AS doc_rowid,
            pd.session_id AS session_id,
            ps.version AS version,
            ps.created_at AS created_at,
            ps.cwd AS cwd,
            ps.parent_session AS parent_session,
            ps.seed_length AS seed_length,
            ps.origin AS origin,
            ps.delegation_depth AS delegation_depth,
            ps.agent_preset AS agent_preset,
            0 AS live,
            1 AS persisted,
            CAST(pd.seq AS INTEGER) AS seq,
            pd.type AS type,
            CAST(pd.time AS INTEGER) AS time,
            pd.surface AS surface,
            CAST(pd.codepoint_length AS INTEGER) AS document_length,
            length(highlight(persisted_docs, 0, ?, '')) - CAST(pd.codepoint_length AS INTEGER) AS match_count
          FROM persisted_docs AS pd
          JOIN persisted_sessions AS ps ON ps.id = pd.session_id
          WHERE persisted_docs MATCH ?
            AND pd.session_id = ?
        )`
    const baseParams: Array<string | number> = targetSource === 'live'
      ? [visible, FTS_HIGHLIGHT_START, ftsExpression, request.sessionId]
      : [FTS_HIGHLIGHT_START, ftsExpression, request.sessionId]
    const bindings = [
      ...baseParams,
      ...eventWhere.params,
      request.limit + 1,
      offset,
    ]
    assertPortableBindingCount(bindings.length)
    const raw = this._requireDb().prepare(`
      ${matchedSql}
      SELECT * FROM matched
      ${where}
      ORDER BY match_count DESC, document_length ASC, time DESC, seq DESC
      LIMIT ? OFFSET ?
    `).all(...bindings) as SqlRow[]
    return readRankedRows(raw)
  }

  private _targetObservation(
    sessionId: SessionId,
    persistenceBinding: PersistenceBinding,
  ): { header: SessionHeader; generation: string; source: 'live' | 'persisted' } {
    const stmts = this._requireStmts()
    const live = stmts.selectLiveTarget.get(sessionId) as (SessionHeaderRow & { generation: number }) | undefined
    if (live !== undefined) {
      return { header: rowHeader(live), generation: `live:${live.generation}`, source: 'live' }
    }
    if (persistenceBinding.service !== undefined) {
      const persisted = stmts.selectPersistedTarget.get(sessionId) as (SessionHeaderRow & { generation: number }) | undefined
      if (persisted !== undefined) {
        return {
          header: rowHeader(persisted),
          generation: `persisted:${this._persistenceEpoch}:${persisted.generation}`,
          source: 'persisted',
        }
      }
    }
    throw new SessionQueryError(
      `session "${sessionId}" not found`,
      'SESSION_QUERY_SESSION_NOT_FOUND',
    )
  }

  private _sessionHit(row: RankedRow, ftsExpression: string): SessionSearchHit {
    return {
      header: rowHeader(row),
      live: row.live === 1,
      persisted: row.persisted === 1,
      bestMatch: this._eventHit(row, ftsExpression),
    }
  }

  private _eventHit(row: RankedRow, ftsExpression: string): SessionEventSearchHit {
    return {
      sessionId: row.session_id as SessionId,
      seq: SessionSeq(row.seq),
      type: row.type as SessionEventSearchHit['type'],
      time: row.time,
      surface: row.surface as SessionEventSearchHit['surface'],
      snippet: makeSnippet(this._markedText(row, ftsExpression), this.config.snippetChars),
    }
  }

  /** Fetch highlighted text only for the final Top-K page rows. */
  private _markedText(row: RankedRow, ftsExpression: string): string {
    const stmts = this._requireStmts()
    const stmt = row.live === 1 ? stmts.highlightLiveDoc : stmts.highlightPersistedDoc
    // Use `rowid >= ? AND rowid <= ?` instead of `rowid = ?`: SQLite FTS5
    // plans `>= / <=` with native docid range seek (`M><`), whereas `rowid = ?`
    // combined with `MATCH` can ignore the rowid filter in SQLite 3.54.
    const result = stmt.get(
      FTS_HIGHLIGHT_START,
      FTS_HIGHLIGHT_END,
      ftsExpression,
      row.doc_rowid,
      row.doc_rowid,
    ) as { marked_text: string } | undefined
    /* v8 ignore next -- rowid came from the same serialized SQLite snapshot */
    if (result === undefined) throw new Error(`missing FTS document rowid ${row.doc_rowid}`)
    return result.marked_text
  }

  private _requireDb(): DatabaseSync {
    /* v8 ignore next -- callers await `_ready`; this guards lifecycle misuse */
    if (this._db === undefined) throw indexClosed()
    return this._db
  }

  private _requireStmts(): PreparedStatements {
    /* v8 ignore next -- `_stmts` is created alongside `_db` in `_open()` */
    if (this._stmts === undefined) throw indexClosed()
    return this._stmts
  }

  private _isClosed(): boolean {
    return this._closed
  }
}

function defaultSqliteCacheSizeKib(env: NodeJS.ProcessEnv = process.env): number {
  let tierOverride: MemoryTier | undefined
  try {
    tierOverride = parseMemoryTier(env.DSH_MEMORY_TIER)
  } catch (_invalidMemoryTier) {
    // Ignore malformed environment overrides so SQLite cache sizing falls back to host RAM.
  }
  const { tier } = resolveMemoryProfile({ ...readHostMemoryInput(), tierOverride })
  return SQLITE_CACHE_SIZE_KIB_BY_TIER[tier]
}

function prepareStatements(db: DatabaseSync): PreparedStatements {
  return {
    selectGlobalGeneration: db.prepare('SELECT global_generation FROM search_state WHERE singleton = 1'),
    updateGlobalGeneration: db.prepare('UPDATE search_state SET global_generation = ? WHERE singleton = 1'),
    selectPersistedSessions: db.prepare('SELECT id, revision, generation FROM persisted_sessions'),
    selectLiveSessions: db.prepare('SELECT id, fingerprint, persisted, generation FROM temp.live_sessions'),
    deletePersistedDocs: db.prepare('DELETE FROM persisted_docs WHERE session_id = ?'),
    deletePersistedSession: db.prepare('DELETE FROM persisted_sessions WHERE id = ?'),
    insertPersistedSession: db.prepare(`
      INSERT INTO persisted_sessions
        (id, version, created_at, cwd, parent_session, seed_length, origin, delegation_depth, agent_preset, revision, generation)
      VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)
    `),
    insertPersistedDoc: db.prepare(`
      INSERT INTO persisted_docs (text, session_id, seq, type, time, surface, codepoint_length)
      VALUES (?, ?, ?, ?, ?, ?, ?)
    `),
    deleteLiveDocs: db.prepare('DELETE FROM temp.live_docs WHERE session_id = ?'),
    deleteLiveSession: db.prepare('DELETE FROM temp.live_sessions WHERE id = ?'),
    insertLiveSession: db.prepare(`
      INSERT INTO temp.live_sessions
        (id, version, created_at, cwd, parent_session, seed_length, origin, delegation_depth, agent_preset, fingerprint, persisted, generation)
      VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)
    `),
    updateLiveSessionMeta: db.prepare(`
      UPDATE temp.live_sessions
      SET fingerprint = ?, persisted = ?, generation = ?
      WHERE id = ?
    `),
    insertLiveDoc: db.prepare(`
      INSERT INTO temp.live_docs (text, session_id, seq, type, time, surface, codepoint_length)
      VALUES (?, ?, ?, ?, ?, ?, ?)
    `),
    selectLiveTarget: db.prepare(`
      SELECT
        id AS session_id, version, created_at, cwd, parent_session, seed_length, origin, delegation_depth, agent_preset, generation
      FROM temp.live_sessions
      WHERE id = ?
    `),
    selectPersistedTarget: db.prepare(`
      SELECT
        id AS session_id, version, created_at, cwd, parent_session, seed_length, origin, delegation_depth, agent_preset, generation
      FROM persisted_sessions
      WHERE id = ?
    `),
    highlightPersistedDoc: db.prepare(
      'SELECT highlight(persisted_docs, 0, ?, ?) AS marked_text FROM persisted_docs WHERE persisted_docs MATCH ? AND rowid >= ? AND rowid <= ?',
    ),
    highlightLiveDoc: db.prepare(
      'SELECT highlight(live_docs, 0, ?, ?) AS marked_text FROM temp.live_docs WHERE live_docs MATCH ? AND rowid >= ? AND rowid <= ?',
    ),
  }
}

function insertDocuments(stmt: StatementSync, documents: readonly SessionEventSearchDocument[]): void {
  for (const document of documents) {
    const text = sanitizeFtsText(document.text)
    stmt.run(
      text,
      document.sessionId,
      document.seq,
      document.type,
      document.time,
      document.surface,
      countCodePoints(text),
    )
  }
}

function buildAppendedLiveDocuments(
  sessionId: SessionId,
  events: readonly SessionEvent[],
): SessionEventSearchDocument[] {
  const documents: SessionEventSearchDocument[] = []
  for (const event of events) {
    const text = extractSessionEventText(event)
    if (text.length === 0) continue
    documents.push({
      sessionId,
      seq: event.seq,
      type: event.type,
      time: event.time,
      surface: isAppendSurfaceEvent(event) ? 'current' : 'log-only',
      text,
    })
  }
  return documents
}

function readIndexedPersistedRows(stmt: StatementSync): IndexedPersistedRow[] {
  return (stmt.all() as SqlRow[]).map(row => ({
    id: row.id as string,
    revision: row.revision as string,
    generation: row.generation as number,
  }))
}

function readIndexedLiveRows(stmt: StatementSync): IndexedLiveRow[] {
  return (stmt.all() as SqlRow[]).map(row => ({
    id: row.id as string,
    fingerprint: row.fingerprint as string,
    persisted: row.persisted as number,
    generation: row.generation as number,
  }))
}

function readRankedRows(rows: readonly SqlRow[]): RankedRow[] {
  return rows.map(row => ({
    doc_rowid: row.doc_rowid as number,
    session_id: row.session_id as string,
    version: row.version as number,
    created_at: row.created_at as number,
    cwd: row.cwd as string | null,
    parent_session: row.parent_session as string | null,
    seed_length: row.seed_length as number | null,
    origin: row.origin as SessionOrigin | null,
    delegation_depth: row.delegation_depth as number | null,
    agent_preset: row.agent_preset as string | null,
    live: row.live as number,
    persisted: row.persisted as number,
    seq: row.seq as number,
    type: row.type as string,
    time: row.time as number,
    surface: row.surface as string,
    match_count: row.match_count as number,
    document_length: row.document_length as number,
  }))
}

/**
 * The header columns both session upserts bind, in the order their INSERT
 * lists them. The two statements differ only in what they append after these.
 * @param header - the session header being written.
 * @returns one bound value per header column.
 */
function headerBindings(
  header: SessionHeader,
  inheritedEventCount: SessionLogOffsetType,
): (string | number | null)[] {
  return [
    header.id,
    header.version,
    header.createdAt,
    header.cwd ?? null,
    header.parentSession ?? null,
    header.isSeeded ? inheritedEventCount : null,
    header.origin ?? null,
    header.delegationDepth ?? null,
    header.agentPreset ?? null,
  ]
}

/**
 * Rank matches using exact FTS5 highlighted-span counts without carrying full
 * highlighted text through `UNION ALL`, `ROW_NUMBER()`, or `ORDER BY` buffers.
 * Full `highlight()` excerpts are fetched afterward only for the Top-K rows.
 */
function selectedDocumentsSql(): { sql: string } {
  return {
    sql: `WITH matched AS (
      SELECT
        pd.rowid AS doc_rowid,
        pd.session_id AS session_id,
        ps.version AS version,
        ps.created_at AS created_at,
        ps.cwd AS cwd,
        ps.parent_session AS parent_session,
        ps.seed_length AS seed_length,
        ps.origin AS origin,
        ps.delegation_depth AS delegation_depth,
        ps.agent_preset AS agent_preset,
        0 AS live,
        1 AS persisted,
        CAST(pd.seq AS INTEGER) AS seq,
        pd.type AS type,
        CAST(pd.time AS INTEGER) AS time,
        pd.surface AS surface,
        CAST(pd.codepoint_length AS INTEGER) AS document_length,
        length(highlight(persisted_docs, 0, ?, '')) - CAST(pd.codepoint_length AS INTEGER) AS match_count
      FROM persisted_docs AS pd
      JOIN persisted_sessions AS ps ON ps.id = pd.session_id
      WHERE persisted_docs MATCH ?
        AND ? = 1
        AND NOT EXISTS (SELECT 1 FROM temp.live_sessions AS ls WHERE ls.id = pd.session_id)
      UNION ALL
      SELECT
        ld.rowid AS doc_rowid,
        ld.session_id AS session_id,
        ls.version AS version,
        ls.created_at AS created_at,
        ls.cwd AS cwd,
        ls.parent_session AS parent_session,
        ls.seed_length AS seed_length,
        ls.origin AS origin,
        ls.delegation_depth AS delegation_depth,
        ls.agent_preset AS agent_preset,
        1 AS live,
        CASE WHEN ? = 1 THEN ls.persisted ELSE 0 END AS persisted,
        CAST(ld.seq AS INTEGER) AS seq,
        ld.type AS type,
        CAST(ld.time AS INTEGER) AS time,
        ld.surface AS surface,
        CAST(ld.codepoint_length AS INTEGER) AS document_length,
        length(highlight(live_docs, 0, ?, '')) - CAST(ld.codepoint_length AS INTEGER) AS match_count
      FROM temp.live_docs AS ld
      JOIN temp.live_sessions AS ls ON ls.id = ld.session_id
      WHERE live_docs MATCH ?
    )`,
  }
}

function selectedDocumentsParams(ftsExpression: string, persistenceVisible: boolean): Array<string | number> {
  const visible = persistenceVisible ? 1 : 0
  return [
    FTS_HIGHLIGHT_START,
    ftsExpression,
    visible,
    visible,
    FTS_HIGHLIGHT_START,
    ftsExpression,
  ]
}

function materializePersistenceSnapshots(
  snapshots: readonly SessionPersistenceSnapshot[],
): Map<SessionId, ObservedPersistedSession> {
  if (!isRuntimeArray(snapshots)) throw new Error('persistence snapshots must be an array')
  const result = new Map<SessionId, ObservedPersistedSession>()
  for (const snapshot of snapshots) {
    if (typeof snapshot.revision !== 'string') {
      throw new Error('persistence snapshot revision must be a string')
    }
    const header = structuredClone(snapshot.header)
    if (result.has(header.id)) {
      throw new Error(`persistence listed duplicate session "${header.id}"`)
    }
    result.set(header.id, { header, revision: snapshot.revision })
  }
  return result
}

function samePersistenceSnapshots(
  before: ReadonlyMap<SessionId, ObservedPersistedSession>,
  after: ReadonlyMap<SessionId, ObservedPersistedSession>,
): boolean {
  if (before.size !== after.size) return false
  for (const [id, first] of before) {
    const second = after.get(id)
    if (
      second === undefined
      || first.revision !== second.revision
      || !sameHeader(first.header, second.header)
    ) return false
  }
  return true
}

function sameSessionIds(
  before: ReadonlySet<SessionId>,
  after: ReadonlyMap<SessionId, ObservedLiveSession>,
): boolean {
  if (before.size !== after.size) return false
  for (const id of before) {
    if (!after.has(id)) return false
  }
  return true
}

function sameHeader(a: SessionHeader, b: SessionHeader): boolean {
  return a.id === b.id
    && a.createdAt === b.createdAt
    && a.cwd === b.cwd
    && a.parentSession === b.parentSession
    && a.isSeeded === b.isSeeded
    && a.origin === b.origin
    && (a.delegationDepth ?? 0) === (b.delegationDepth ?? 0)
    && a.agentPreset === b.agentPreset
}

function rowHeader(row: SessionHeaderRow): SessionHeader {
  return {
    version: SESSION_FORMAT_VERSION,
    id: row.session_id as SessionId,
    createdAt: row.created_at,
    ...row.cwd === null ? {} : { cwd: row.cwd },
    ...row.parent_session === null ? {} : { parentSession: row.parent_session as SessionId },
    isSeeded: row.seed_length !== null,
    ...row.origin === null ? {} : { origin: row.origin },
    ...row.delegation_depth === null ? {} : { delegationDepth: row.delegation_depth },
    ...row.agent_preset === null ? {} : { agentPreset: row.agent_preset },
  }
}

function page<Row, Item>(
  rows: readonly Row[],
  limit: number,
  convert: (row: Row) => Item,
  nextCursor: (offset: number) => SessionSearchCursorValue,
  offset: number,
): SessionSearchPage<Item> {
  const hasMore = rows.length > limit
  return {
    items: rows.slice(0, limit).map(convert),
    ...hasMore ? { nextCursor: nextCursor(offset + limit) } : {},
  }
}

function encodeCursor(payload: CursorPayload): SessionSearchCursorValue {
  return brandString<SessionSearchCursorValue>(Buffer.from(JSON.stringify(payload), 'utf8').toString('base64url'))
}

function decodeCursor(
  cursor: SessionSearchCursorValue,
  instance: string,
  scope: CursorPayload['scope'],
  fingerprint: string,
  generation: string,
): number {
  let decoded: Partial<CursorPayload>
  try {
    decoded = JSON.parse(Buffer.from(cursor, 'base64url').toString('utf8')) as Partial<CursorPayload>
  } catch (error: unknown) {
    throw invalidCursor(error)
  }
  if (
    decoded.version !== 1
    || decoded.instance !== instance
    || decoded.scope !== scope
    || decoded.fingerprint !== fingerprint
    || !Number.isSafeInteger(decoded.offset)
    || decoded.offset === undefined
    || decoded.offset < 0
  ) {
    throw invalidCursor(new Error('cursor does not belong to this normalized request'))
  }
  if (decoded.generation !== generation) {
    throw new SessionQueryError(
      'session-search cursor is stale because its relevant corpus changed',
      'SESSION_QUERY_STALE_CURSOR',
    )
  }
  return decoded.offset
}

function invalidCursor(cause: unknown): SessionQueryError {
  return new SessionQueryError(
    'session-search cursor is invalid',
    'SESSION_QUERY_INVALID_CURSOR',
    { cause },
  )
}

function resolveConfig(config: Config): ResolvedConfig {
  const resolved: ResolvedConfig = {
    path: config.path,
    openAt: config.openAt ?? 'startup',
    journalMode: config.journalMode ?? 'wal',
    defaultLimit: config.defaultLimit ?? SESSION_QUERY_SQLITE_DEFAULT_LIMIT,
    maxLimit: config.maxLimit ?? SESSION_QUERY_SQLITE_MAX_LIMIT,
    snippetChars: config.snippetChars ?? SESSION_QUERY_SQLITE_SNIPPET_CHARS,
    readWindowMax: config.readWindowMax ?? SESSION_QUERY_READ_WINDOW_MAX,
    persistedReadConcurrency: config.persistedReadConcurrency
      ?? SESSION_QUERY_DEFAULT_PERSISTED_INSPECT_CONCURRENCY,
    indexBatchSize: config.indexBatchSize ?? DEFAULT_INDEX_BATCH_SIZE,
    sqliteCacheSizeKib: config.sqliteCacheSizeKib ?? defaultSqliteCacheSizeKib(),
    preparedSessionCacheSize: config.preparedSessionCacheSize
      ?? SESSION_QUERY_DEFAULT_PREPARED_SESSION_CACHE_SIZE,
    preparedSessionCacheMaxBytes: config.preparedSessionCacheMaxBytes
      ?? defaultPreparedSessionCacheMaxBytes(),
  }
  if (typeof resolved.path !== 'string' || resolved.path.trim().length === 0) {
    throw invalidConfig('path must not be blank')
  }
  const openPhases: readonly string[] = ['startup', 'first-search', 'never']
  if (!openPhases.includes(resolved.openAt)) throw invalidConfig('openAt is not supported')
  assertPageLimit('defaultLimit', resolved.defaultLimit)
  assertPageLimit('maxLimit', resolved.maxLimit)
  assertPositiveInteger('snippetChars', resolved.snippetChars)
  if (!Number.isInteger(resolved.readWindowMax) || resolved.readWindowMax < 0) {
    throw invalidConfig('readWindowMax must be a non-negative integer')
  }
  if (
    !Number.isSafeInteger(resolved.persistedReadConcurrency)
    || resolved.persistedReadConcurrency < 1
  ) {
    throw invalidConfig('persistedReadConcurrency must be a positive safe integer')
  }
  if (
    !Number.isSafeInteger(resolved.indexBatchSize)
    || resolved.indexBatchSize < 1
  ) {
    throw invalidConfig('indexBatchSize must be a positive safe integer')
  }
  if (
    !Number.isSafeInteger(resolved.sqliteCacheSizeKib)
    || resolved.sqliteCacheSizeKib < 1
    || resolved.sqliteCacheSizeKib > MAX_SQLITE_CACHE_SIZE_KIB
  ) {
    throw invalidConfig(`sqliteCacheSizeKib must be a safe integer between 1 and ${MAX_SQLITE_CACHE_SIZE_KIB}`)
  }
  if (
    !Number.isSafeInteger(resolved.preparedSessionCacheSize)
    || resolved.preparedSessionCacheSize < 1
  ) {
    throw invalidConfig('preparedSessionCacheSize must be a positive safe integer')
  }
  if (
    !Number.isSafeInteger(resolved.preparedSessionCacheMaxBytes)
    || resolved.preparedSessionCacheMaxBytes < 0
  ) {
    throw invalidConfig('preparedSessionCacheMaxBytes must be a non-negative safe integer')
  }
  if (resolved.defaultLimit > resolved.maxLimit) {
    throw invalidConfig('defaultLimit must be less than or equal to maxLimit')
  }
  const journalModes: readonly string[] = ['wal', 'delete', 'truncate', 'persist']
  if (!journalModes.includes(resolved.journalMode)) throw invalidConfig('journalMode is not supported')
  return resolved
}

function assertPositiveInteger(name: string, value: number): void {
  if (!Number.isInteger(value) || value < 1) throw invalidConfig(`${name} must be a positive integer`)
}

function assertPageLimit(name: string, value: number): void {
  if (!Number.isSafeInteger(value) || value < 1 || value > SQLITE_MAX_PAGE_LIMIT) {
    throw invalidConfig(`${name} must be an integer between 1 and ${SQLITE_MAX_PAGE_LIMIT}`)
  }
}

function invalidConfig(detail: string): SessionQueryError {
  return new SessionQueryError(
    `session-search SQLite config: ${detail}`,
    'SESSION_QUERY_INVALID_CONFIG',
  )
}

function indexClosed(): SessionQueryError {
  return new SessionQueryError('session-search SQLite index is closed', 'SESSION_QUERY_INDEX_FAILED')
}

function assertNotAborted(signal: AbortSignal | undefined): void {
  if (signal?.aborted) {
    throw new SessionQueryError('session-search aborted', 'SESSION_QUERY_ABORTED')
  }
}

function waitWithAbort<T>(promise: Promise<T>, signal: AbortSignal | undefined): Promise<T> {
  if (signal === undefined) return promise
  if (signal.aborted) return Promise.reject(new SessionQueryError('session-search aborted', 'SESSION_QUERY_ABORTED'))
  return new Promise<T>((resolve, reject) => {
    const onAbort = () => {
      reject(new SessionQueryError('session-search aborted', 'SESSION_QUERY_ABORTED'))
    }
    signal.addEventListener('abort', onAbort, { once: true })
    promise.then(
      (value) => {
        signal.removeEventListener('abort', onAbort)
        resolve(value)
      },
      (error: unknown) => {
        signal.removeEventListener('abort', onAbort)
        reject(asError(error))
      },
    )
  })
}

function isAbort(error: unknown): boolean {
  return error instanceof SessionQueryError && error.code === 'SESSION_QUERY_ABORTED'
}

function asError(error: unknown): Error {
  return error instanceof Error
    ? error
    : new Error('session-search dependency rejected with a non-Error value', { cause: error })
}

function errorMessage(error: unknown): string {
  return error instanceof Error ? error.message : 'unknown error'
}

function isRuntimeArray(value: unknown): boolean {
  return Array.isArray(value)
}

export default SqliteSessionQueryEngine
