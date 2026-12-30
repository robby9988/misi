/** Public configuration and typed failures for the combined session-query service. */

import { HarnessError } from '@deepseek-ai/dsh-error'
import {
  parseMemoryTier,
  readHostMemoryInput,
  resolveMemoryProfile,
  type HostMemoryInput,
  type MemoryTier,
} from '@deepseek-ai/dsh-memory-profile'

/** Default maximum `before`/`after` raw-event window. */
export const SESSION_QUERY_READ_WINDOW_MAX = 50

/** Default maximum number of concurrent persisted-log reads in one batch read. */
export const SESSION_QUERY_DEFAULT_PERSISTED_INSPECT_CONCURRENCY = 4

/** Default maximum number of cold prepared-Session observations retained for reuse. */
export const SESSION_QUERY_DEFAULT_PREPARED_SESSION_CACHE_SIZE = 5

const MIB = 1024 * 1024

const PREPARED_SESSION_CACHE_MAX_BYTES_BY_TIER: Readonly<Record<MemoryTier, number>> = {
  low: 32 * MIB,
  balanced: 64 * MIB,
  high: 128 * MIB,
}

/**
 * Resolve the default byte budget for cold prepared-Session observations from the host memory profile.
 * Honors a valid `DSH_MEMORY_TIER` environment override when present.
 * @param env - process environment inspected for `DSH_MEMORY_TIER`.
 * @param host - host RAM and parallelism measurements; defaults to the live machine.
 * @returns default byte ceiling for unpinned prepared observations (`low`: 32 MiB, `balanced`: 64 MiB, `high`: 128 MiB).
 */
export function defaultPreparedSessionCacheMaxBytes(
  env: NodeJS.ProcessEnv = process.env,
  host: HostMemoryInput = readHostMemoryInput(),
): number {
  let tierOverride: MemoryTier | undefined
  try {
    tierOverride = parseMemoryTier(env.DSH_MEMORY_TIER)
  } catch (_invalidMemoryTier) {
    // Ignore malformed environment overrides so query startup falls back to host RAM detection.
  }
  const { tier } = resolveMemoryProfile({ ...host, tierOverride })
  return PREPARED_SESSION_CACHE_MAX_BYTES_BY_TIER[tier]
}

/** Backend-independent configuration inherited by every session-query implementation. */
export interface Config {
  /** Maximum accepted raw read context on either side. Defaults to 50. */
  readWindowMax?: number
  /** Maximum concurrent persisted-log reads in one batch read. Defaults to 4. */
  persistedReadConcurrency?: number
  /**
   * Maximum cold prepared-Session observations retained for reuse, keyed by
   * durable revision. Entries pinned by active observation leases do not count
   * against this bound until released. Defaults to 5.
   */
  preparedSessionCacheSize?: number
  /**
   * Maximum estimated retained bytes across cold prepared-Session observations
   * held for reuse. Entries pinned by active observation leases survive until
   * released; `0` disables retaining unpinned entries. Defaults to a memory-tier
   * budget (`low`: 32 MiB, `balanced`: 64 MiB, `high`: 128 MiB).
   */
  preparedSessionCacheMaxBytes?: number
}

/** Stable machine-routable failure taxonomy for session reads, traces, and search. */
export type SessionQueryErrorCode =
  | 'SESSION_QUERY_ABORTED'
  | 'SESSION_QUERY_CORRUPT_SESSION'
  | 'SESSION_QUERY_EVENT_NOT_FOUND'
  | 'SESSION_QUERY_INDEX_FAILED'
  | 'SESSION_QUERY_INVALID_CONFIG'
  | 'SESSION_QUERY_INVALID_CURSOR'
  | 'SESSION_QUERY_INVALID_FILTER'
  | 'SESSION_QUERY_INVALID_LIMIT'
  | 'SESSION_QUERY_INVALID_QUERY'
  | 'SESSION_QUERY_INVALID_LINEAGE'
  | 'SESSION_QUERY_INVALID_SURFACE'
  | 'SESSION_QUERY_INVALID_WINDOW'
  | 'SESSION_QUERY_PERSISTENCE_FAILED'
  | 'SESSION_QUERY_SEARCH_DISABLED'
  | 'SESSION_QUERY_SESSION_NOT_FOUND'
  | 'SESSION_QUERY_STALE_CURSOR'
  | 'SESSION_QUERY_SOURCE_CONFLICT'

/** Typed session-query failure whose `code` is one closed taxonomy member. */
export class SessionQueryError extends HarnessError {
  declare readonly code: SessionQueryErrorCode

  // The base stores the value; this signature narrows its open string code.
  // oxlint-disable-next-line typescript/no-useless-constructor
  constructor(message: string, code: SessionQueryErrorCode, options?: ErrorOptions) {
    super(message, code, options)
  }
}
