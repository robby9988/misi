/** Hardware safety ceilings for Desktop processes and PTC workers. */

/** Number of bytes in one gibibyte. */
export const GIB = 1024 ** 3

/** Memory class selected by total host memory or an explicit override. */
export type MemoryTier = 'low' | 'balanced' | 'high'

/** Host measurements used to select and constrain a memory profile. */
export interface HostMemoryInput {
  /** Total physical memory in bytes, independent of current free memory. */
  readonly totalMemoryBytes: number
  /** Positive integer count of parallel tasks available to the process. */
  readonly availableParallelism: number
}

/** Host measurements and the caller's optional tier selection. */
export interface MemoryProfileInput extends HostMemoryInput {
  /** Overrides memory-based selection while retaining the host's parallelism limit. */
  readonly tierOverride?: MemoryTier | undefined
}

/** Hardware safety ceilings and the measurements used to compute them. */
export interface MemoryProfile extends HostMemoryInput {
  /** Effective tier after applying the optional override. */
  readonly tier: MemoryTier
  /** Maximum JavaScript heap for a Desktop renderer in MB. */
  readonly rendererHeapMb: number
  /** Maximum JavaScript heap for the Desktop Host in MB. */
  readonly hostHeapMb: number
  /** Maximum JavaScript heap per PTC worker in MB. */
  readonly ptcWorkerHeapMb: number
  /** Maximum concurrent PTC workers, reserving one parallel task when possible. */
  readonly ptcMaxWorkers: number
  /** Desktop disk cache ceiling in bytes. Undefined leaves sizing to the runtime. */
  readonly diskCacheBytes: number | undefined
}

const CEILINGS = {
  low: {
    rendererHeapMb: 1024,
    hostHeapMb: 1536,
    ptcWorkerHeapMb: 256,
    ptcMaxWorkers: 2,
    diskCacheBytes: 64 * 1024 ** 2,
  },
  balanced: {
    rendererHeapMb: 2048,
    hostHeapMb: 3072,
    ptcWorkerHeapMb: 512,
    ptcMaxWorkers: 4,
    diskCacheBytes: undefined,
  },
  high: {
    rendererHeapMb: 4096,
    hostHeapMb: 4096,
    ptcWorkerHeapMb: 1024,
    ptcMaxWorkers: 8,
    diskCacheBytes: undefined,
  },
}

/**
 * Parse an environment or configuration override.
 * @param value - Exact tier name, an empty string, or an absent setting.
 * @returns The selected tier, or undefined for an empty or absent setting.
 * @throws RangeError for any other value.
 */
export function parseMemoryTier(value: string | undefined): MemoryTier | undefined {
  if (value === undefined || value === '') return undefined
  if (value === 'low' || value === 'balanced' || value === 'high') return value
  throw new RangeError('Memory tier must be low, balanced, or high.')
}

function tierForMemory(bytes: number): MemoryTier {
  if (bytes <= 8 * GIB) return 'low'
  if (bytes <= 16 * GIB) return 'balanced'
  return 'high'
}

/**
 * Resolve hardware safety ceilings from the supplied measurements alone.
 * @param input - Total memory, available parallelism and an optional tier override.
 * @returns A fresh profile with at least one worker and the selected tier's limits.
 */
export function resolveMemoryProfile(input: MemoryProfileInput): MemoryProfile {
  const { totalMemoryBytes, availableParallelism, tierOverride } = input
  const tier = tierOverride ?? tierForMemory(totalMemoryBytes)
  const ceilings = CEILINGS[tier]
  return {
    tier,
    totalMemoryBytes,
    availableParallelism,
    ...ceilings,
    ptcMaxWorkers: Math.min(ceilings.ptcMaxWorkers, Math.max(1, availableParallelism - 1)),
  }
}
