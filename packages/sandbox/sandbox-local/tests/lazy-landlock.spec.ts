/** Verify sandbox-local defers loading @deepseek-ai/node-addon-system/landlock-run off Linux Landlock paths. */

import { describe, expect, it } from 'vitest'
import { Context } from '@deepseek-ai/cordis'
import { LocalSandboxProvider } from '@deepseek-ai/dsh-sandbox-local'
import { isLandlockRunLoaded, landlockProfileArgs } from '../src/profiles.ts'

describe('sandbox-local lazy landlock-run loading', () => {
  it('does not load landlock-run on import or non-Landlock confinement, and loads it when Landlock runs', async () => {
    expect(isLandlockRunLoaded()).toBe(false)

    const ctx = new Context()
    await ctx.plugin(LocalSandboxProvider, {})
    const sandbox = ctx.sandbox as LocalSandboxProvider

    sandbox.internals = { platform: 'darwin', seatbeltExec: '/usr/bin/sandbox-exec' }
    await sandbox.confine(['true'], { mode: 'read-only', workspaceRoot: '/ws' })
    expect(isLandlockRunLoaded()).toBe(false)

    expect(landlockProfileArgs({ mode: 'read-only', workspaceRoot: '/ws' })).toEqual(['--ro', '/', '--rw', '/dev/null'])
    expect(isLandlockRunLoaded()).toBe(true)

    await ctx.fiber.dispose()
  })
})
