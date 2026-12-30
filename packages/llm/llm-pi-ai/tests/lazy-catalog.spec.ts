/** Verify llm-pi-ai defers loading @earendil-works/pi-ai/providers/all when no providers are configured. */

import { mkdtemp, rm } from 'node:fs/promises'
import { tmpdir } from 'node:os'
import { join } from 'node:path'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { Context } from '@deepseek-ai/cordis'
import AuthorizationService from '@deepseek-ai/dsh-authorization'
import LocalCredentialProvider from '@deepseek-ai/dsh-credentials-local'
import LlmRuntime from '@deepseek-ai/dsh-llm'
import { recordKeyFor } from '../src/auth.ts'

const loadTracker = vi.hoisted(() => ({ imports: 0 }))

vi.mock('@earendil-works/pi-ai/providers/all', async (importOriginal) => {
  loadTracker.imports += 1
  return await importOriginal<typeof import('@earendil-works/pi-ai/providers/all')>()
})

import * as LlmPiAi from '../src/index.ts'
import { isPiAiCatalogLoaded, loadPiAiProvidersAll } from '../src/catalog.ts'

const tempDirs: string[] = []

afterEach(async () => {
  await Promise.all(tempDirs.splice(0).map(dir => rm(dir, { recursive: true, force: true })))
})

describe('llm-pi-ai lazy catalog loading', () => {
  it('does not load @earendil-works/pi-ai/providers/all during apply() with empty config', async () => {
    expect(loadTracker.imports).toBe(0)
    expect(isPiAiCatalogLoaded()).toBe(false)

    const dir = await mkdtemp(join(tmpdir(), 'dsh-pi-lazy-'))
    tempDirs.push(dir)
    const ctx = new Context()
    await ctx.plugin(LlmRuntime)
    await ctx.plugin(LocalCredentialProvider, { path: join(dir, '.credentials.yaml'), watch: false })
    await ctx.plugin(AuthorizationService)
    await ctx.plugin(LlmPiAi, {})

    expect(loadTracker.imports).toBe(0)
    expect(isPiAiCatalogLoaded()).toBe(false)
    expect(ctx.llm.listProviders()).toEqual([])
    expect(ctx.llm.listConfigurableProviders().length).toBeGreaterThan(30)
    expect(ctx.llm.listConfigurableProviders().find(entry => entry.provider === 'openai')).toMatchObject({
      defaultBaseURL: 'https://api.openai.com/v1',
      nativeAuth: { env: ['OPENAI_API_KEY'], oauth: true },
    })
    expect(ctx.authorization.describe(recordKeyFor('openai-codex'))?.methods.map(method => method.id)).toEqual(['oauth'])
    expect(loadTracker.imports).toBe(0)
    expect(isPiAiCatalogLoaded()).toBe(false)

    // First catalog/discovery load shares a singleflight dynamic import.
    const [first, second] = await Promise.all([loadPiAiProvidersAll(), loadPiAiProvidersAll()])
    expect(first).toBe(second)
    expect(loadTracker.imports).toBe(1)
    expect(isPiAiCatalogLoaded()).toBe(true)

    await expect(ctx.llm.discoverModels('llm-pi-ai', { provider: 'deepseek' })).resolves.not.toHaveLength(0)
    expect(loadTracker.imports).toBe(1)

    await ctx.fiber.dispose()
  })
})
