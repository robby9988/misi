/** Desktop memory limit resolution and Chromium command-line switch wiring. */

import { GIB } from '@deepseek-ai/dsh-memory-profile'
import { describe, expect, it, vi } from 'vitest'
import { applyDesktopChromiumMemorySwitches, resolveDesktopMemoryProfile } from '../src/memory-limits.ts'

describe('resolveDesktopMemoryProfile', () => {
  it.each([
    [8, 'low', 1024, 1536, 64 * 1024 ** 2],
    [16, 'balanced', 2048, 3072, undefined],
    [32, 'high', 4096, 4096, undefined],
  ] as const)('selects %i GiB ceilings (%s)', (gib, tier, rendererHeapMb, hostHeapMb, diskCacheBytes) => {
    const warn = vi.fn()
    const profile = resolveDesktopMemoryProfile({}, { totalMemoryBytes: gib * GIB, availableParallelism: 8 }, warn)
    expect(profile).toMatchObject({ tier, rendererHeapMb, hostHeapMb, diskCacheBytes })
    expect(warn).not.toHaveBeenCalled()
  })

  it('applies valid DSH_MEMORY_TIER overrides and falls back with a warning on invalid values', () => {
    const warn = vi.fn()
    const host = { totalMemoryBytes: 32 * GIB, availableParallelism: 8 }
    expect(resolveDesktopMemoryProfile({ DSH_MEMORY_TIER: 'low' }, host, warn)).toMatchObject({
      tier: 'low', rendererHeapMb: 1024, hostHeapMb: 1536, diskCacheBytes: 64 * 1024 ** 2,
    })
    expect(warn).not.toHaveBeenCalled()

    expect(resolveDesktopMemoryProfile({ DSH_MEMORY_TIER: 'bogus' }, host, warn)).toMatchObject({
      tier: 'high', rendererHeapMb: 4096, hostHeapMb: 4096, diskCacheBytes: undefined,
    })
    expect(warn).toHaveBeenCalledOnce()
    expect(warn.mock.calls[0]![0]).toContain('DSH_MEMORY_TIER="bogus"')
  })

  it('uses process.env and live host measurements by default', () => {
    const profile = resolveDesktopMemoryProfile()
    expect(['low', 'balanced', 'high']).toContain(profile.tier)
  })
})

describe('applyDesktopChromiumMemorySwitches', () => {
  it('appends js-flags and disk-cache-size when bounded', () => {
    const commandLine = { getSwitchValue: vi.fn(() => ''), appendSwitch: vi.fn() }
    applyDesktopChromiumMemorySwitches(commandLine, { rendererHeapMb: 1024, diskCacheBytes: 67_108_864 })
    expect(commandLine.appendSwitch.mock.calls).toEqual([
      ['js-flags', '--max-old-space-size=1024'],
      ['disk-cache-size', '67108864'],
    ])
  })

  it('preserves existing js-flags and omits disk-cache-size when unbounded', () => {
    const commandLine = { getSwitchValue: vi.fn(() => '  --expose-gc --trace-gc  '), appendSwitch: vi.fn() }
    applyDesktopChromiumMemorySwitches(commandLine, { rendererHeapMb: 4096, diskCacheBytes: undefined })
    expect(commandLine.appendSwitch.mock.calls).toEqual([
      ['js-flags', '--expose-gc --trace-gc --max-old-space-size=4096'],
    ])
  })
})
