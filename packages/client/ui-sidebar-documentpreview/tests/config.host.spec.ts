/** The Host entry declares the browser preview limits as synced Config and serves nothing itself. */
import { Context } from '@deepseek-ai/cordis'
import { expect, it, onTestFinished } from 'vitest'
import * as host from '../src/index.ts'
import { EXCEL_DEFAULTS, OFFICE_DEFAULTS, PDF_DEFAULTS } from '../src/defaults.ts'

it('resolves each limit object to the shared defaults and rejects out-of-range limits', () => {
  const config = host.Config({})
  expect(config.office.get()).toEqual(OFFICE_DEFAULTS)
  expect(config.excel.get()).toEqual(EXCEL_DEFAULTS)
  expect(config.pdf.get()).toEqual(PDF_DEFAULTS)
  expect(OFFICE_DEFAULTS).toEqual({ maxCachedEntries: 8, maxCachedBytes: 64 * 1024 * 1024, maxPending: 8, maxReaders: 32 })
  expect(EXCEL_DEFAULTS).toEqual({ maxBytes: 16 * 1024 * 1024, maxCells: 250_000, timeoutMs: 15_000 })
  expect(PDF_DEFAULTS).toEqual({ preloadViewports: 1, releaseViewports: 3 })
  expect(host.Config({ office: { maxCachedEntries: 2 } }).office.get()).toEqual({ ...OFFICE_DEFAULTS, maxCachedEntries: 2 })
  expect(host.Config({ pdf: { preloadViewports: 2, releaseViewports: 5 } }).pdf.get()).toEqual({ preloadViewports: 2, releaseViewports: 5 })
  for (const key of ['maxCachedEntries', 'maxCachedBytes', 'maxPending', 'maxReaders']) expect(() => host.Config({ office: { [key]: 0 } })).toThrow()
  for (const key of ['maxBytes', 'maxCells', 'timeoutMs']) expect(() => host.Config({ excel: { [key]: 0 } })).toThrow()
  expect(() => host.Config({ excel: { timeoutMs: 2_147_483_648 } })).toThrow()
  for (const key of ['preloadViewports', 'releaseViewports']) expect(() => host.Config({ pdf: { [key]: 0 } })).toThrow()
  expect(() => host.Config({ pdf: { preloadViewports: 4, releaseViewports: 2 } })).toThrow(/releaseViewports must be at least/)
})

it('activates without Host behavior', async () => {
  const ctx = new Context()
  onTestFinished(async () => { await ctx.fiber.dispose() })
  const fiber = ctx.plugin(host, {})
  await fiber.await()
  await fiber.dispose()
})
