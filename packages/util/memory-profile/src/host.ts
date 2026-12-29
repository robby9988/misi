/** Node host measurements for the memory profile resolver. */

import { availableParallelism, totalmem } from 'node:os'
import type { HostMemoryInput } from './profile.ts'

/**
 * Read the current host measurements for one profile resolution.
 * @returns Total physical memory in bytes and the process's available parallelism.
 */
export function readHostMemoryInput(): HostMemoryInput {
  return { totalMemoryBytes: totalmem(), availableParallelism: availableParallelism() }
}
