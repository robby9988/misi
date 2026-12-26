/** Hardware-bounded multi-tier worker cap and idle reclamation policy for Node PTC. */

import {
  parseMemoryTier,
  readHostMemoryInput,
  resolveMemoryProfile,
  type HostMemoryInput,
  type MemoryProfile,
  type MemoryTier,
} from '@deepseek-ai/dsh-memory-profile'

/** Resolved worker-count and heap ceilings anchored to the host hardware profile. */
export interface PtcHardwareLimits {
  readonly profile: MemoryProfile
  /** Conservative starting worker tier before repeated pressure scales up. */
  readonly baseMaxWorkers: number
  /** Hard upper bound enforced against both configuration and dynamic scaling. */
  readonly hardMaxWorkers: number
  /** Default V8 old-generation heap cap in MiB when configuration omits it. */
  readonly defaultWorkerHeapMb: number
}

/** Optional overrides accepted when resolving hardware limits. */
export interface PtcHardwareLimitInput {
  readonly memoryTier?: MemoryTier | undefined
  readonly initialMaxWorkers?: number | undefined
  readonly maxWorkers?: number | undefined
}

/**
 * Resolve PTC worker ceilings from host RAM and parallelism plus optional overrides.
 * Explicit `maxWorkers` and `initialMaxWorkers` are always clamped to the hardware ceiling.
 * @param config - Optional tier and worker-count preferences from plugin Config.
 * @param env - Process environment checked for `DSH_MEMORY_TIER` when Config omits `memoryTier`.
 * @param host - Host memory and parallelism measurements; defaults to the live machine.
 * @returns Hardware-bounded base tier, hard ceiling, and default per-worker heap limit.
 */
export function resolvePtcHardwareLimits(
  config: PtcHardwareLimitInput,
  env: NodeJS.ProcessEnv = process.env,
  host: HostMemoryInput = readHostMemoryInput(),
): PtcHardwareLimits {
  let envTier: MemoryTier | undefined
  if (config.memoryTier === undefined) {
    try {
      envTier = parseMemoryTier(env.DSH_MEMORY_TIER)
    } catch (_invalidEnvTier) {
      // Ignore malformed environment overrides so PTC does not fail at startup.
    }
  }
  const profile = resolveMemoryProfile({ ...host, tierOverride: config.memoryTier ?? envTier })
  const hardwareMax = profile.ptcMaxWorkers
  const hardMaxWorkers = Math.min(config.maxWorkers ?? hardwareMax, hardwareMax)
  const defaultBase = profile.tier === 'low' ? 1 : 2
  const baseMaxWorkers = Math.min(config.initialMaxWorkers ?? defaultBase, hardMaxWorkers)
  return {
    profile,
    baseMaxWorkers,
    hardMaxWorkers,
    defaultWorkerHeapMb: profile.ptcWorkerHeapMb,
  }
}

/** Dynamic multi-tier worker cap that scales up under repeated pressure and steps back down when idle. */
export class PtcWorkerTierController {
  private cap: number
  private readonly pressure: number[] = []

  /**
   * @param baseMaxWorkers - Starting worker cap for steady-state operation.
   * @param hardMaxWorkers - Hardware ceiling that dynamic escalation can never exceed.
   * @param escalationThreshold - Cap-pressure events within `escalationWindowMs` required to raise the cap by 1.
   * @param escalationWindowMs - Sliding window in milliseconds for counting pressure events.
   */
  constructor(
    readonly baseMaxWorkers: number,
    readonly hardMaxWorkers: number,
    private readonly escalationThreshold: number,
    private readonly escalationWindowMs: number,
  ) {
    this.cap = baseMaxWorkers
  }

  /** Active worker count limit before escalation or eviction. */
  get currentCap(): number {
    return this.cap
  }

  /**
   * Record one request that hit the active worker cap and step up one tier if pressure persists.
   * @param now - Current epoch time in milliseconds.
   * @returns Whether the active cap stepped up by one tier.
   */
  recordPressure(now: number): boolean {
    if (this.cap === this.hardMaxWorkers) return false
    const cutoff = now - this.escalationWindowMs
    while (this.pressure.length > 0 && (this.pressure[0] as number) <= cutoff) this.pressure.shift()
    this.pressure.push(now)
    if (this.pressure.length >= this.escalationThreshold) {
      this.cap += 1
      this.pressure.length = 0
      return true
    }
    return false
  }

  /**
   * Lower an elevated cap once idle reclamation brings the pool back down.
   * @param activeWorkers - Number of live workers remaining in the pool.
   */
  stepDownIfUnderutilized(activeWorkers: number): void {
    if (this.cap > this.baseMaxWorkers && activeWorkers < this.cap) {
      this.cap = Math.max(this.baseMaxWorkers, activeWorkers)
    }
  }

  /**
   * Select the idle timeout for the pool's current tier: elevated workers reclaim faster.
   * @param activeWorkers - Current count of live workers in the pool.
   * @param idleTimeoutMs - Base-tier idle timeout in milliseconds (`0` disables automatic reclamation).
   * @param elevatedIdleTimeoutMs - Faster idle timeout used while live workers exceed `baseMaxWorkers`.
   * @returns Delay in milliseconds before an idle worker is disposed, or `0` when disabled.
   */
  idleTimeoutFor(activeWorkers: number, idleTimeoutMs: number, elevatedIdleTimeoutMs: number): number {
    if (idleTimeoutMs === 0) return 0
    return activeWorkers > this.baseMaxWorkers ? Math.min(idleTimeoutMs, elevatedIdleTimeoutMs) : idleTimeoutMs
  }
}
