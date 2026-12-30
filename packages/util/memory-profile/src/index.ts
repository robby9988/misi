/** Public API for selecting memory limits from host or caller-supplied measurements. */

export {
  readHostMemoryInput,
  resolveHostMemoryProfile,
  resolveHostRuntimeMemoryBudgets,
} from './host.ts'
export {
  GIB,
  MIB,
  type HostMemoryInput,
  type MemoryProfile,
  type MemoryProfileInput,
  type MemoryTier,
  type RuntimeMemoryBudgets,
  parseMemoryTier,
  resolveMemoryProfile,
  resolveRuntimeMemoryBudgets,
} from './profile.ts'
