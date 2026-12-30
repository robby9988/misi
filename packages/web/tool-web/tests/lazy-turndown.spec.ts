/** Verify web_fetch defers loading turndown and its GFM plugin until the first HTML conversion. */

import { Context } from '@deepseek-ai/cordis'
import AgentRegistry, { agentEvents, type Agent, type ModelSelection } from '@deepseek-ai/dsh-agent'
import { brandString } from '@deepseek-ai/dsh-brand'
import type { ToolCallId } from '@deepseek-ai/dsh-llm/types'
import { createScope } from '@deepseek-ai/dsh-scope'
import type { SessionId } from '@deepseek-ai/dsh-session'
import SessionProjectionRegistry from '@deepseek-ai/dsh-session-projection'
import SystemPrompt from '@deepseek-ai/dsh-system-prompt'
import * as NativeToolRegistry from '@deepseek-ai/dsh-tool-registry-native'
import { executeToolFixture } from '@deepseek-ai/dsh-tool-testkit'
import ToolRuntime from '@deepseek-ai/dsh-tools'
import { ToolStep } from '@deepseek-ai/dsh-tools/pipeline'
import WebRuntime, { type WebFetchProvider } from '@deepseek-ai/dsh-web'
import { describe, expect, it, vi } from 'vitest'

const loadTracker = vi.hoisted(() => ({ turndown: 0, gfm: 0 }))

vi.mock('turndown', async (importOriginal) => {
  loadTracker.turndown += 1
  return await importOriginal<typeof import('turndown')>()
})

vi.mock('@joplin/turndown-plugin-gfm', async (importOriginal) => {
  loadTracker.gfm += 1
  return await importOriginal<Record<string, unknown>>()
})

import * as ToolWeb from '../src/index.ts'

describe('tool-web lazy turndown loading', () => {
  it('does not load turndown on import, registration, or plain-text fetches, and loads it on first HTML fetch', async () => {
    expect(loadTracker).toEqual({ turndown: 0, gfm: 0 })

    const ctx = new Context()
    await ctx.plugin(SessionProjectionRegistry)
    await ctx.plugin(SystemPrompt)
    await ctx.plugin(ToolRuntime)
    await ctx.plugin(NativeToolRegistry)
    await ctx.plugin(AgentRegistry)
    await ctx.plugin(WebRuntime, { fetchProvider: 'stub' })
    const provider: WebFetchProvider = {
      id: 'stub',
      available: () => true,
      fetch: async request => ({
        url: request.url,
        statusCode: 200,
        truncated: false,
        body: request.url.endsWith('.txt')
          ? { kind: 'text', content: 'plain text' }
          : { kind: 'html', content: '<h1>Lazy</h1><p>Loaded</p>' },
      }),
    }
    ctx.web.registerFetchProvider(provider)
    const fiber = await ctx.plugin(ToolWeb, { search: false, fetch: true })
    const current = (): Readonly<ModelSelection> | undefined => ({ provider: 'test', model: 'test' })
    const agent = { id: brandString<SessionId>('lazy-web'), session: { requestContext: () => undefined }, model: { current } } as Agent
    await ctx.plugin(Object.assign((inner: Context) => { createScope(inner, agent) }, { inject: ['tools'] }))
    await agentEvents(ctx, agent).serial('agent/created', { source: 'startup' })

    expect(loadTracker).toEqual({ turndown: 0, gfm: 0 })

    const call = (id: string, url: string) => executeToolFixture(ctx, {
      agent,
      toolStep: ToolStep.capture(ctx.tools, agent),
      signal: new AbortController().signal,
      callId: brandString<ToolCallId>(id),
      name: 'web_fetch',
      arguments: { url },
    })

    const textOut = await call('c1', 'https://example.test/readme.txt')
    expect(textOut.isError).toBe(false)
    expect(loadTracker).toEqual({ turndown: 0, gfm: 0 })

    const [htmlOne, htmlTwo] = await Promise.all([
      call('c2', 'https://example.test/page-1'),
      call('c3', 'https://example.test/page-2'),
    ])
    expect(htmlOne.isError).toBe(false)
    expect(htmlTwo.isError).toBe(false)
    expect(htmlOne.content.map(b => b.type === 'text' ? b.text : '').join('')).toContain('# Lazy')
    expect(loadTracker).toEqual({ turndown: 1, gfm: 1 })

    await fiber.dispose()
  })
})
