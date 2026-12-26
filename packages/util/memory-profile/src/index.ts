/** Public API for selecting memory limits from host or caller-supplied measurements. */

export { readHostMemoryInput } from './host.ts'
export {
  GIB,
  type HostMemoryInput,
  type MemoryProfile,
  type MemoryProfileInput,
  type MemoryTier,
  parseMemoryTier,
  resolveMemoryProfile,
} from './profile.ts'
