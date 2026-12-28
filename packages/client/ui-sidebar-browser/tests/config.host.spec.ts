/** The Host entry declares the Desktop webview guest budget as synced Config. */
import { Context } from '@deepseek-ai/cordis'
import { expect, it, onTestFinished } from 'vitest'
import * as host from '../src/index.ts'
import { WEBVIEW_DEFAULTS } from '../src/defaults.ts'

it('defaults the shared webview budget to two guests and accepts explicit 1–64 overrides', () => {
  expect(WEBVIEW_DEFAULTS).toEqual({ maxLive: 2 })
  expect(host.Config({}).webview.get()).toEqual({ maxLive: 2 })
  expect(host.Config({ webview: { maxLive: 1 } }).webview.get()).toEqual({ maxLive: 1 })
  expect(host.Config({ webview: { maxLive: 64 } }).webview.get()).toEqual({ maxLive: 64 })
  for (const maxLive of [0, 65, 1.5, -1]) expect(() => host.Config({ webview: { maxLive } })).toThrow()
})

it('activates without Host behavior', async () => {
  const ctx = new Context()
  onTestFinished(async () => { await ctx.fiber.dispose() })
  const fiber = ctx.plugin(host, {})
  await fiber.await()
  await fiber.dispose()
})
