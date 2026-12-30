/** Hardware safety ceilings for Desktop processes, PTC workers, and Host runtimes. */

/** Number of bytes in one mebibyte. */
export const MIB = 1024 ** 2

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

/** Tiered cache and pool budgets shared across Host runtime subsystems. */
export interface RuntimeMemoryBudgets {
  /** Effective tier that selected these budgets. */
  readonly tier: MemoryTier
  /** Default retained UTF-16 text byte ceiling for local filesystem read caching. */
  readonly fsReadCacheMaxBytes: number
  /** Default maximum concurrent language-server instances per stdio LSP provider. */
  readonly lspMaxInstances: number
  /** Default maximum retained output bytes in the Office conversion cache. */
  readonly officeKitCacheMaxBytes: number
  /** Default window surface allocation budget for frame forwarding in `auto` mode. */
  readonly frameForwardingMaxBytes: number
  /** Default cumulative byte ceiling across local spill directories. */
  readonly spillMaxTotalBytes: number
}

const RUNTIME_BUDGETS: Record<MemoryTier, Omit<RuntimeMemoryBudgets, 'tier'>> = {
  low: {
    fsReadCacheMaxBytes: 16 * MIB,
    lspMaxInstances: 1,
    officeKitCacheMaxBytes: 32 * MIB,
    frameForwardingMaxBytes: 256 * MIB,
    spillMaxTotalBytes: 256 * MIB,
  },
  balanced: {
    fsReadCacheMaxBytes: 32 * MIB,
    lspMaxInstances: 2,
    officeKitCacheMaxBytes: 64 * MIB,
    frameForwardingMaxBytes: 512 * MIB,
    spillMaxTotalBytes: 512 * MIB,
  },
  high: {
    fsReadCacheMaxBytes: 64 * MIB,
    lspMaxInstances: 4,
    officeKitCacheMaxBytes: 128 * MIB,
    frameForwardingMaxBytes: 1024 * MIB,
    spillMaxTotalBytes: 1024 * MIB,
  },
}

/**
 * Resolve tiered runtime cache and pool budgets from a memory profile or tier name.
 * @param source - A resolved {@link MemoryProfile} (or any object carrying `tier`) or an explicit {@link MemoryTier}.
 * @returns Fresh runtime budgets for the selected tier.
 */
export function resolveRuntimeMemoryBudgets(
  source: MemoryTier | Pick<MemoryProfile, 'tier'>,
): RuntimeMemoryBudgets {
  const tier = typeof source === 'string' ? source : source.tier
  return { tier, ...RUNTIME_BUDGETS[tier] }
}
