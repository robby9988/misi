/** Host memory tiers, resource ceilings and override parsing. */

import { availableParallelism, totalmem } from 'node:os'
import { describe, expect, it } from 'vitest'
import {
  GIB,
  MIB,
  parseMemoryTier,
  readHostMemoryInput,
  resolveHostMemoryProfile,
  resolveHostRuntimeMemoryBudgets,
  resolveMemoryProfile,
  resolveRuntimeMemoryBudgets,
} from '../src/index.ts'

describe('resolveMemoryProfile', () => {
  it('selects all low ceilings at exactly 8 GiB', () => {
    expect(resolveMemoryProfile({ totalMemoryBytes: 8 * GIB, availableParallelism: 16 })).toStrictEqual({
      tier: 'low',
      totalMemoryBytes: 8_589_934_592,
      availableParallelism: 16,
      rendererHeapMb: 1024,
      hostHeapMb: 1536,
      ptcWorkerHeapMb: 256,
      ptcMaxWorkers: 2,
      diskCacheBytes: 67_108_864,
    })
  })

  it.each([8 * GIB + 1, 16 * GIB])('selects balanced ceilings at %i bytes', (totalMemoryBytes) => {
    expect(resolveMemoryProfile({ totalMemoryBytes, availableParallelism: 16 })).toStrictEqual({
      tier: 'balanced',
      totalMemoryBytes,
      availableParallelism: 16,
      rendererHeapMb: 2048,
      hostHeapMb: 3072,
      ptcWorkerHeapMb: 512,
      ptcMaxWorkers: 4,
      diskCacheBytes: undefined,
    })
  })

  it('selects all high ceilings at 32 GiB', () => {
    expect(resolveMemoryProfile({ totalMemoryBytes: 32 * GIB, availableParallelism: 16 })).toStrictEqual({
      tier: 'high',
      totalMemoryBytes: 34_359_738_368,
      availableParallelism: 16,
      rendererHeapMb: 4096,
      hostHeapMb: 4096,
      ptcWorkerHeapMb: 1024,
      ptcMaxWorkers: 8,
      diskCacheBytes: undefined,
    })
  })

  it('keeps one worker on a single processor just above 16 GiB', () => {
    expect(resolveMemoryProfile({ totalMemoryBytes: 16 * GIB + 1, availableParallelism: 1 }))
      .toMatchObject({ tier: 'high', ptcMaxWorkers: 1 })
  })

  it('uses the override while preserving the measurements and reserving one parallel task', () => {
    const host = { totalMemoryBytes: 8 * GIB, availableParallelism: 4 }
    expect(resolveMemoryProfile({ ...host, tierOverride: parseMemoryTier('high') })).toMatchObject({
      ...host,
      tier: 'high',
      rendererHeapMb: 4096,
      ptcMaxWorkers: 3,
      diskCacheBytes: undefined,
    })
  })
})

describe('parseMemoryTier', () => {
  it.each(['low', 'balanced', 'high'])('accepts %s', (value) => {
    expect(parseMemoryTier(value)).toBe(value)
  })

  it.each([undefined, ''])('leaves selection to the resolver for %j', (value) => {
    expect(parseMemoryTier(value)).toBeUndefined()
  })

  it.each(['auto', 'LOW', ' ', 'high '])('rejects %j and names the supported tiers', (value) => {
    expect(() => parseMemoryTier(value)).toThrow(RangeError)
    expect(() => parseMemoryTier(value)).toThrow('Memory tier must be low, balanced, or high.')
  })
})

it('reads total memory and available parallelism from the current host', () => {
  expect(readHostMemoryInput()).toStrictEqual({
    totalMemoryBytes: totalmem(),
    availableParallelism: availableParallelism(),
  })
})

describe('resolveRuntimeMemoryBudgets', () => {
  it.each([
    ['low', {
      tier: 'low',
      fsReadCacheMaxBytes: 16 * MIB,
      lspMaxInstances: 1,
      officeKitCacheMaxBytes: 32 * MIB,
      frameForwardingMaxBytes: 256 * MIB,
      spillMaxTotalBytes: 256 * MIB,
    }],
    ['balanced', {
      tier: 'balanced',
      fsReadCacheMaxBytes: 32 * MIB,
      lspMaxInstances: 2,
      officeKitCacheMaxBytes: 64 * MIB,
      frameForwardingMaxBytes: 512 * MIB,
      spillMaxTotalBytes: 512 * MIB,
    }],
    ['high', {
      tier: 'high',
      fsReadCacheMaxBytes: 64 * MIB,
      lspMaxInstances: 4,
      officeKitCacheMaxBytes: 128 * MIB,
      frameForwardingMaxBytes: 1024 * MIB,
      spillMaxTotalBytes: 1024 * MIB,
    }],
  ] as const)('selects %s runtime budgets from a tier name and from a resolved profile', (tier, expected) => {
    expect(resolveRuntimeMemoryBudgets(tier)).toStrictEqual(expected)
    const profile = resolveMemoryProfile({ totalMemoryBytes: 8 * GIB, availableParallelism: 8, tierOverride: tier })
    expect(resolveRuntimeMemoryBudgets(profile)).toStrictEqual(expected)
  })
})

describe('resolveHostMemoryProfile and resolveHostRuntimeMemoryBudgets', () => {
  it('applies explicit override over DSH_MEMORY_TIER and ignores malformed env values', () => {
    expect(resolveHostMemoryProfile('low', { DSH_MEMORY_TIER: 'high' }).tier).toBe('low')
    expect(resolveHostMemoryProfile(undefined, { DSH_MEMORY_TIER: 'balanced' }).tier).toBe('balanced')
    const expectedHost = resolveMemoryProfile(readHostMemoryInput())
    expect(resolveHostMemoryProfile(undefined, { DSH_MEMORY_TIER: 'invalid-tier' })).toStrictEqual(expectedHost)
    expect(resolveHostRuntimeMemoryBudgets('low', {})).toStrictEqual(resolveRuntimeMemoryBudgets('low'))
    expect(resolveHostRuntimeMemoryBudgets(undefined, { DSH_MEMORY_TIER: 'high' }))
      .toStrictEqual(resolveRuntimeMemoryBudgets('high'))
  })
})
