import { Context } from '@deepseek-ai/cordis'
import { describe, expect, it } from 'vitest'
import { installWindowsOfficeCapabilities, readWindowsOfficeCapabilities } from '../src/windows-office-capabilities.ts'

describe.skipIf(process.platform !== 'win32')('windows-office-capabilities', () => {
  it('reads Office COM registration flags via advapi32 without spawning PowerShell', async () => {
    const start = performance.now()
    const result = await readWindowsOfficeCapabilities(new AbortController().signal)
    const elapsedMs = performance.now() - start
    expect(result).toBeDefined()
    expect(typeof result?.excel).toBe('boolean')
    expect(typeof result?.word).toBe('boolean')
    expect(typeof result?.outlook).toBe('boolean')
    expect(elapsedMs).toBeLessThan(1000)
  })

  it('memoizes results across callers on the same Host context and honors abort', async () => {
    const ctx = new Context()
    try {
      installWindowsOfficeCapabilities(ctx)
      const accessor = ctx.get('windowsOfficeCapabilities')
      expect(accessor).toBeTypeOf('function')
      const [first, second] = await Promise.all([
        accessor!(new AbortController().signal),
        accessor!(new AbortController().signal),
      ])
      expect(first).toEqual(second)
      const aborted = new AbortController()
      aborted.abort(new Error('cancelled'))
      await expect(accessor!(aborted.signal)).rejects.toThrow('cancelled')
    } finally {
      await ctx.fiber.dispose()
    }
  })
})
