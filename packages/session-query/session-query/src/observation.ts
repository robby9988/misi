/** Shared live/prepared observations for Session page and lifecycle consumers. */

import type { Context } from '@deepseek-ai/cordis'
import { SessionLogOffset, SessionSeq } from '@deepseek-ai/dsh-session'
import type { Session, SessionEvent, SessionHeader, SessionId , SessionLogOffset as SessionLogOffsetType , SessionSeqCursor } from '@deepseek-ai/dsh-session'
import type SessionPersistence from '@deepseek-ai/dsh-session-persistence'
import type {
  SessionPersistenceRevision,
  SessionPersistenceSnapshot,
} from '@deepseek-ai/dsh-session-persistence'
import type { ProjectionSnapshot } from '@deepseek-ai/dsh-session-projection'
import type {} from '@deepseek-ai/dsh-session-projection-cache'
import {
  SESSION_QUERY_DEFAULT_PREPARED_SESSION_CACHE_SIZE,
  SessionQueryError,
  defaultPreparedSessionCacheMaxBytes,
} from './config.ts'
import { readColdSessionLog, type ColdSessionLog } from './cold-read.ts'

const PREPARED_SESSION_BASE_BYTES = 1024
const OBJECT_OVERHEAD_BYTES = 64
const PROPERTY_OVERHEAD_BYTES = 16
const PRIMITIVE_SLOT_BYTES = 8
const STRING_OVERHEAD_BYTES = 32

/**
 * Estimate the retained JavaScript heap footprint of one prepared Session's immutable log.
 * Walks the acyclic event tree iteratively without allocating serialized string copies.
 * @param events - balanced immutable event log retained by a prepared observation.
 * @returns positive estimated byte size.
 */
export function estimatePreparedSessionBytes(events: readonly SessionEvent[]): number {
  let bytes = PREPARED_SESSION_BASE_BYTES + events.length * PRIMITIVE_SLOT_BYTES
  const stack: unknown[] = []
  for (let i = 0; i < events.length; i += 1) stack.push(events[i])
  while (stack.length > 0) {
    const value = stack.pop()
    if (typeof value === 'string') {
      bytes += STRING_OVERHEAD_BYTES + value.length * 2
    } else if (value === null || typeof value !== 'object') {
      bytes += PRIMITIVE_SLOT_BYTES
    } else if (Array.isArray(value)) {
      bytes += OBJECT_OVERHEAD_BYTES + value.length * PRIMITIVE_SLOT_BYTES
      for (let i = 0; i < value.length; i += 1) stack.push(value[i])
    } else {
      bytes += OBJECT_OVERHEAD_BYTES
      for (const key in value) {
        bytes += PROPERTY_OVERHEAD_BYTES + key.length * 2
        stack.push((value as Record<string, unknown>)[key])
      }
    }
  }
  return bytes
}

/** One exact immutable Session cut retained for the caller's read lifetime. */
export interface SessionObservation extends Disposable {
  /** Whether the cut came from an attached Session or a retained preparation. */
  readonly source: 'live' | 'prepared'
  /** Immutable Session identity metadata. */
  readonly header: SessionHeader
  /** Exact fork-inherited event count paired with {@link header}. */
  readonly inheritedEventCount: SessionLogOffsetType
  /**
   * Cold observations only: how many of {@link events} are stored, before the
   * interrupted-turn repairs the read appended in memory. A live observation
   * omits it; every live event is stored or drained before a sharing fork.
   */
  readonly persistedEventCount?: SessionLogOffsetType
  /**
   * Immutable contiguous events at {@link cursor}. A live observation
   * materializes this array on first read, so a consumer that reads only the
   * header, cursor, or projections never copies the log.
   */
  readonly events: readonly SessionEvent[]
  /** Last observed event seq, or -1 for an empty log. */
  readonly cursor: SessionSeqCursor
  /** Durable source revision for a cold prepared observation. */
  readonly revision?: SessionPersistenceRevision
  /** Exact projection baseline at {@link cursor}, when the registry is mounted. */
  readonly projections?: ProjectionSnapshot
  /**
   * Retain the same immutable cut for another Host owner.
   * @returns an independently disposable lease over this observation.
   */
  retain(): SessionObservation
}

/** Projection work and cancellation requested for one exact observation. */
export interface SessionObservationOptions {
  /** Optional cancellation while resolving a cold source. */
  readonly signal?: AbortSignal
  /** Whether to compute every projection or leave projection state untouched. */
  readonly projectionMode?: 'all' | 'none'
}

/**
 * One reusable cold observation: an unpublished restored Session plus the
 * exact balanced log it represents, valid while the producing persistence
 * instance still reports the same revision.
 */
interface PreparedEntry {
  readonly persistedEventCount: SessionLogOffsetType
  /** Stable service identity whose `stat` produced this revision; proxy references are not instance identities. */
  readonly persistenceIdentity: symbol
  /** Durable revision observed by `stat` immediately before the log read. */
  readonly revision: SessionPersistenceRevision
  /** Unpublished Session restored from the balanced log; never entered into the store. */
  readonly session: Session
  /** Immutable balanced log (stored events plus in-memory interrupted-turn closers). */
  readonly events: readonly SessionEvent[]
  /** Estimated retained JavaScript heap footprint for byte-budget LRU eviction. */
  readonly estimatedBytes: number
  /** Active observation leases pin this entry against capacity eviction. */
  refs: number
}

/**
 * Builds point observations without a corpus listing preflight.
 *
 * Cold reads are cached per session id, keyed by the persistence instance and
 * the `stat` revision observed before the log read: an unchanged revision
 * reuses the restored Session without re-reading the log. The cache is bounded
 * by both entry count and estimated retained bytes (least-recently-used unpinned
 * entries are evicted past either limit), and entries pinned by active leases
 * survive eviction and replacement — a lease's cut stays valid for the lease
 * lifetime even after a newer revision lands.
 */
export class SessionObservationReader {
  private readonly cache = new Map<SessionId, PreparedEntry>()
  private cachedBytes = 0

  /**
   * @param ctx - context carrying Session and optional persistence/projection services.
   * @param cacheCapacity - maximum unpinned cold observations retained for reuse.
   * @param cacheMaxBytes - maximum estimated retained bytes across cold observations (`0` disables retaining unpinned entries).
   */
  constructor(
    private readonly ctx: Context,
    private readonly cacheCapacity: number = SESSION_QUERY_DEFAULT_PREPARED_SESSION_CACHE_SIZE,
    private readonly cacheMaxBytes: number = defaultPreparedSessionCacheMaxBytes(),
  ) {
    this.ctx.on('session/created', (session) => { this.deleteFromCache(session.id) })
  }

  /**
   * Observe one live-preferred Session and retain a cold preparation until disposal.
   * @param sessionId - logical Session identity.
   * @param options - cancellation and all-or-none projection computation for this read.
   * @returns one exact immutable observation.
   * @throws {@link SessionQueryError} with code `SESSION_QUERY_CORRUPT_SESSION` when live or prepared projection computation fails.
   */
  async read(
    sessionId: SessionId,
    options: SessionObservationOptions = {},
  ): Promise<SessionObservation> {
    const { signal, projectionMode = 'all' } = options
    for (;;) {
      throwIfObservationAborted(signal)
      const live = this.ctx.sessions.get(sessionId)
      if (live !== undefined) return this.live(live, projectionMode)
      const persistence = this.ctx.get('sessionPersistence')
      if (persistence === undefined) throw notFound(sessionId)

      const snapshot = await statSessionSource(persistence, sessionId, signal, 'observation')
      const attachedDuringStat = this.ctx.sessions.get(sessionId)
      if (attachedDuringStat !== undefined) {
        return this.live(attachedDuringStat, projectionMode)
      }
      if (snapshot === undefined) throw notFound(sessionId)
      let entry = this.cachedEntry(persistence.identity, sessionId, snapshot.revision)
      if (entry === undefined) {
        const loaded = await this.loadSource(persistence, sessionId, signal)
        throwIfObservationAborted(signal)
        const attached = this.ctx.sessions.get(sessionId)
        if (attached !== undefined) return this.live(attached, projectionMode)
        // The handle marks persisted events as adoptable; synthetic closers
        // are owned by this read, so the combined seed needs no copy.
        const seed = loaded.events
        let session: Session
        try {
          session = this.ctx.sessions.prepare(sessionId, {
            seed,
            meta: structuredClone(loaded.header),
            inheritedEventCount: loaded.inheritedEventCount,
            eventState: loaded.eventState,
          })
        } catch (error: unknown) {
          // The store rejects an id with a live owner: that owner is the
          // fresher source, so retry the live path. Any other rejection means
          // the stored log failed restore validation.
          if (this.ctx.sessions.get(sessionId) !== undefined) continue
          throw new SessionQueryError(
            `stored session "${sessionId}" is corrupt: ${errorMessage(error)}`,
            'SESSION_QUERY_CORRUPT_SESSION',
            { cause: error },
          )
        }
        const frozenEvents = Object.freeze(seed)
        entry = {
          persistedEventCount: loaded.persistedEventCount,
          persistenceIdentity: persistence.identity,
          revision: snapshot.revision,
          session,
          events: frozenEvents,
          estimatedBytes: estimatePreparedSessionBytes(frozenEvents),
          refs: 0,
        }
        this.store(sessionId, entry)
      }

      let projections: ProjectionSnapshot | undefined
      try {
        projections = projectionMode === 'none' ? undefined : this.preparedProjections(entry)
      } catch (error: unknown) {
        throw new SessionQueryError(
          `failed to project session "${sessionId}": ${errorMessage(error)}`,
          'SESSION_QUERY_CORRUPT_SESSION',
          { cause: error },
        )
      }
      return this.preparedLease(sessionId, entry, projections)
    }
  }

  /** Read the complete balanced cold log, mapping backend failures to the query taxonomy. */
  private async loadSource(
    persistence: SessionPersistence,
    sessionId: SessionId,
    signal: AbortSignal | undefined,
  ): Promise<ColdSessionLog> {
    try {
      return await readColdSessionLog(persistence, sessionId, signal)
    } catch (error: unknown) {
      throwIfObservationAborted(signal)
      throw mapPersistenceFailure(sessionId, error)
    }
  }

  /** Return a still-valid cached entry and mark it most recently used. */
  private cachedEntry(
    persistenceIdentity: symbol,
    sessionId: SessionId,
    revision: SessionPersistenceRevision,
  ): PreparedEntry | undefined {
    const cached = this.cache.get(sessionId)
    if (cached === undefined || cached.persistenceIdentity !== persistenceIdentity || cached.revision !== revision) {
      return undefined
    }
    this.cache.delete(sessionId)
    this.cache.set(sessionId, cached)
    return cached
  }

  /** Remove one cached entry and subtract its tracked byte footprint. */
  private deleteFromCache(sessionId: SessionId): void {
    const existing = this.cache.get(sessionId)
    if (existing === undefined) return
    this.cache.delete(sessionId)
    this.cachedBytes -= existing.estimatedBytes
  }

  /** Whether retained entries exceed either the count ceiling or the byte budget. */
  private isOverBudget(): boolean {
    return this.cache.size > this.cacheCapacity || this.cachedBytes > this.cacheMaxBytes
  }

  /** Insert or replace the entry for one id, then evict past the count and byte budgets. */
  private store(sessionId: SessionId, entry: PreparedEntry): void {
    // Replacing a stale revision only drops the map's reference; live leases
    // keep the old entry alive through their own references.
    this.deleteFromCache(sessionId)
    this.cache.set(sessionId, entry)
    this.cachedBytes += entry.estimatedBytes
    this.evictPastCapacity(entry)
  }

  /**
   * Evict oldest unpinned entries until the cache fits its count and byte budgets again.
   * Runs on store and whenever a lease release unpins an entry, so leases
   * that pinned every candidate cannot leave the cache over budget for good.
   * @param keep - the entry being stored, about to be leased; never evicted.
   */
  private evictPastCapacity(keep?: PreparedEntry): void {
    if (!this.isOverBudget()) return
    for (const [id, candidate] of this.cache) {
      if (candidate === keep || candidate.refs > 0) continue
      this.deleteFromCache(id)
      if (!this.isOverBudget()) return
    }
  }

  /** Build one disposable lease over a cached entry, pinning it until every lease releases. */
  private preparedLease(
    sessionId: SessionId,
    entry: PreparedEntry,
    projections: ProjectionSnapshot | undefined,
  ): SessionObservation {
    entry.refs += 1
    const lease = (): SessionObservation => {
      let disposed = false
      return {
        source: 'prepared',
        header: entry.session.header,
        inheritedEventCount: entry.session.inheritedEventCount,
        persistedEventCount: entry.persistedEventCount,
        events: entry.events,
        cursor: entry.events.at(-1)?.seq ?? -1,
        revision: entry.revision,
        ...projections === undefined ? {} : { projections },
        retain: () => {
          if (disposed) throw new Error(`session observation "${sessionId}" is disposed`)
          entry.refs += 1
          return lease()
        },
        [Symbol.dispose]: () => {
          if (disposed) return
          disposed = true
          entry.refs -= 1
          if (entry.refs === 0) this.evictPastCapacity()
        },
      }
    }
    return lease()
  }

  private live(
    session: Session,
    projectionMode: NonNullable<SessionObservationOptions['projectionMode']>,
  ): SessionObservation {
    // An entered Session is visible to readers before its creation announcement.
    this.deleteFromCache(session.id)
    // The cut is the log length now. The log only appends, so the prefix
    // below `seq` is the same array whenever a consumer first reads `events`.
    const seq = session.seq
    let materialized: readonly SessionEvent[] | undefined
    let projections: ProjectionSnapshot | undefined
    try {
      projections = projectionMode === 'none'
        ? undefined
        : this.ctx.get('sessionProjections')?.snapshot(session)
    } catch (error: unknown) {
      throw new SessionQueryError(
        `failed to project session "${session.id}": ${errorMessage(error)}`,
        'SESSION_QUERY_CORRUPT_SESSION',
        { cause: error },
      )
    }
    const lease = (): SessionObservation => {
      let disposed = false
      return {
        source: 'live',
        header: session.header,
        inheritedEventCount: session.inheritedEventCount,
        get events() {
          // oxlint-disable-next-line typescript/no-deprecated -- Existing Session history read; migration deferred.
          materialized ??= session.snapshotEvents(SessionLogOffset(0), seq)
          return materialized
        },
        cursor: seq === 0 ? -1 : SessionSeq(seq - 1),
        ...projections === undefined ? {} : { projections },
        retain: () => {
          if (disposed) throw new Error(`session observation "${session.id}" is disposed`)
          return lease()
        },
        [Symbol.dispose]: () => { disposed = true },
      }
    }
    return lease()
  }

  private preparedProjections(entry: PreparedEntry): ProjectionSnapshot | undefined {
    const registry = this.ctx.get('sessionProjections')
    if (registry === undefined) return undefined
    const cache = this.ctx.get('sessionProjectionCache')
    return cache === undefined
      ? registry.hydrate(entry.session, {}, entry.events, SessionLogOffset(0))
      : cache.hydratePrepared(entry.session, entry.events)
  }
}

/**
 * Look up one stored header and check the requested identity before opening a log.
 * @param persistence - current persistence provider.
 * @param sessionId - requested Session.
 * @param signal - cancellation shared with the subsequent log read.
 * @param mode - corpus reads follow listing visibility and propagate the caller's abort reason.
 * @returns the stored snapshot, or undefined so the caller can recheck live ownership.
 * @throws SessionQueryError for conflicting data, observation cancellation, or provider failure.
 */
export async function statSessionSource(
  persistence: SessionPersistence,
  sessionId: SessionId,
  signal: AbortSignal | undefined,
  mode: 'corpus' | 'observation',
): Promise<SessionPersistenceSnapshot | undefined> {
  const checkAbort = () => {
    if (mode === 'corpus') signal?.throwIfAborted()
    else throwIfObservationAborted(signal)
  }
  let snapshot: SessionPersistenceSnapshot | undefined
  try {
    snapshot = await persistence.stat(sessionId, signal === undefined ? undefined : { signal })
  } catch (error: unknown) {
    checkAbort()
    // Both storage providers omit unreadable headers from list(). Body failures come from the read handle.
    if (mode === 'corpus' && (hasErrorName(error, 'SessionPersistenceCorruptionError')
      || hasErrorName(error, 'SessionFormatUnsupportedError'))) return undefined
    throw mapPersistenceFailure(sessionId, error)
  }
  checkAbort()
  if (snapshot !== undefined && snapshot.header.id !== sessionId) {
    throw new SessionQueryError(
      `session persistence returned "${snapshot.header.id}" for "${sessionId}"`,
      'SESSION_QUERY_SOURCE_CONFLICT',
    )
  }
  return snapshot
}

function throwIfObservationAborted(signal: AbortSignal | undefined): void {
  if (signal?.aborted !== true) return
  throw new SessionQueryError(
    'session observation was aborted',
    'SESSION_QUERY_ABORTED',
    { cause: signal.reason },
  )
}

function mapPersistenceFailure(sessionId: SessionId, error: unknown): SessionQueryError {
  if (hasErrorName(error, 'SessionPersistenceNotFoundError')) return notFound(sessionId, error)
  if (hasErrorName(error, 'SessionPersistenceCorruptionError')) {
    return new SessionQueryError(
      `stored session "${sessionId}" is corrupt: ${error.message}`,
      'SESSION_QUERY_CORRUPT_SESSION',
      { cause: error },
    )
  }
  return new SessionQueryError(
    `failed to observe session "${sessionId}": ${errorMessage(error)}`,
    'SESSION_QUERY_PERSISTENCE_FAILED',
    { cause: error },
  )
}

function notFound(sessionId: SessionId, cause?: unknown): SessionQueryError {
  return new SessionQueryError(
    `session "${sessionId}" not found`,
    'SESSION_QUERY_SESSION_NOT_FOUND',
    cause === undefined ? undefined : { cause },
  )
}

function errorMessage(error: unknown): string {
  return error instanceof Error ? error.message : 'unknown error'
}

function hasErrorName(error: unknown, name: string): error is Error {
  return error instanceof Error && error.name === name
}
