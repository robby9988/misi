/** Node host measurements for the memory profile resolver. */

import { availableParallelism, totalmem } from 'node:os'
import {
  parseMemoryTier,
  resolveMemoryProfile,
  resolveRuntimeMemoryBudgets,
  type HostMemoryInput,
  type MemoryProfile,
  type MemoryTier,
  type RuntimeMemoryBudgets,
} from './profile.ts'

/**
 * Read the current host measurements for one profile resolution.
 * @returns Total physical memory in bytes and the process's available parallelism.
 */
export function readHostMemoryInput(): HostMemoryInput {
  return { totalMemoryBytes: totalmem(), availableParallelism: availableParallelism() }
}

/**
 * Resolve the current host's memory profile, applying an explicit override or a valid
 * `DSH_MEMORY_TIER` environment override when present.
 * @param tierOverride - Explicit memory tier that takes precedence over `env.DSH_MEMORY_TIER`.
 * @param env - Process environment inspected for `DSH_MEMORY_TIER`; defaults to `process.env`.
 * @returns The resolved hardware profile for the current host.
 */
export function resolveHostMemoryProfile(
  tierOverride?: MemoryTier,
  env: NodeJS.ProcessEnv = process.env,
): MemoryProfile {
  let effectiveOverride = tierOverride
  if (effectiveOverride === undefined) {
    try {
      effectiveOverride = parseMemoryTier(env.DSH_MEMORY_TIER)
    } catch (_invalidEnvTier) {
      // Ignore malformed environment overrides so host startup falls back to physical memory sizing.
    }
  }
  return resolveMemoryProfile({ ...readHostMemoryInput(), tierOverride: effectiveOverride })
}

/**
 * Resolve tiered Host runtime cache and pool budgets for the current machine.
 * @param tierOverride - Explicit memory tier that takes precedence over `env.DSH_MEMORY_TIER`.
 * @param env - Process environment inspected for `DSH_MEMORY_TIER`; defaults to `process.env`.
 * @returns The selected tier's runtime memory budgets.
 */
export function resolveHostRuntimeMemoryBudgets(
  tierOverride?: MemoryTier,
  env: NodeJS.ProcessEnv = process.env,
): RuntimeMemoryBudgets {
  return resolveRuntimeMemoryBudgets(resolveHostMemoryProfile(tierOverride, env))
}
