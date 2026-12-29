import { createRequire } from 'node:module'
import SessionProjectionRegistry from '@deepseek-ai/dsh-session-projection'
import * as NativeToolRegistry from '@deepseek-ai/dsh-tool-registry-native'
import { Context } from '@deepseek-ai/cordis'
import type { Agent } from '@deepseek-ai/dsh-agent'
import { ToolStep } from '@deepseek-ai/dsh-tools/pipeline'
import SystemPrompt from '@deepseek-ai/dsh-system-prompt'
import ToolRegistry, { defineTool, type ToolDefinition } from '@deepseek-ai/dsh-tools'
import { describe, expect, it } from 'vitest'
import { queryServiceApi } from '../src/api-catalog.ts'
import DynamicCordisRunnerService from '../src/index.ts'
import { hostInspectProviders } from '../src/inspect-providers.ts'

/**
 * The runner registers the first-party Host inspect providers once per
 * process beside its inspection registry. Several presets that mount
 * `tool-cordis` over the shared registry are covered by
 * `apps/cli/tests/web-agent-presets.e2e.ts`.
 */

async function host(): Promise<Context> {
  const ctx = new Context()
  // The tool registry injects `systemPrompt`; nothing under test registers a prompt section.
  await ctx.plugin(SessionProjectionRegistry)
  await ctx.plugin(SystemPrompt)
  await ctx.plugin(ToolRegistry)
  await ctx.plugin(NativeToolRegistry)
  return ctx
}

describe('the first-party Host inspect providers', () => {
  it('exposes Schedule submission, candidate text, and persistence acknowledgement', () => {
    const result = queryServiceApi('schedule')
    const acknowledgement: unknown = expect.stringContaining(
      'Resolves when the Session inbox and task receipt are both persisted, not when the model responds.',
    )
    expect(result).toHaveProperty('service.access.hardDependency', {
      inject: ['schedule'], expression: 'ctx.schedule',
    })
    expect(result).toHaveProperty('service.methods', expect.arrayContaining([expect.objectContaining({
      signature: 'async submit(id: ScheduleId, candidate: AutomationCandidate): Promise<void>',
      returns: acknowledgement,
    })]))
    const declaration: unknown = expect.stringMatching(/\breadonly text:\s*string;/)
    expect(result).toHaveProperty('referencedTypes', expect.arrayContaining([expect.objectContaining({
      name: 'AutomationCandidate', declaration,
    })]))
  })

  it('registers with the runner and withdraws on disposal', async () => {
    const ctx = await host()
    const fiber = ctx.plugin(DynamicCordisRunnerService, {})
    await fiber
    const registry = ctx.cordisInspect

    expect(registry.list().map(provider => provider.id)).toEqual(['Service', 'Event', 'Config', 'Runtime', 'Tool', 'Agent'])

    await fiber.dispose()
    expect(registry.list()).toEqual([])
    await ctx.fiber.dispose()
  })

  it('answers the Runtime version query with the running DSH version', async () => {
    const ctx = await host()
    await ctx.plugin(DynamicCordisRunnerService, {})
    const agent = { ctx } as never
    const signal = new AbortController().signal
    expect(await ctx.cordisInspect.query('host', 'Runtime', 'getVersion', undefined, agent, signal)).toEqual({ version: (createRequire(import.meta.url)('@deepseek-ai/dsh-app-boot/package.json') as { version: string }).version })
    await ctx.fiber.dispose()
  })

  it('keeps the root listing separate from the calling step and excludes program-only bindings', async () => {
    const ctx = new Context()
    await ctx.plugin(SessionProjectionRegistry)
    await ctx.plugin(SystemPrompt)
    await ctx.plugin(ToolRegistry)
    const tool = (name: string): ToolDefinition => defineTool({
      name, description: name, parameters: {},
      output: { schema: { type: 'string' }, render: (_args, value) => [{ type: 'text', text: value }] },
      execute: () => Promise.resolve(name),
    })
    ctx.tools.register(tool('read'))
    const program = tool('program')
    ctx.tools.setRoot({ register: () => () => {}, include: () => () => {}, get: name => name === 'program' ? program : undefined, getAll: () => [program] })
    const provider = hostInspectProviders(ctx).find(candidate => candidate.manifest.id === 'Tool')!
    const agent = { ctx } as Agent
    const signal = new AbortController().signal
    const toolStep = ToolStep.capture(ctx.tools, agent)
    expect(await provider.query('listTools', undefined, { agent, signal })).toMatchObject({
      basis: 'registry', names: ['program'], tools: [{ name: 'program' }],
    })
    expect(await provider.query('listTools', undefined, { agent, signal, toolStep })).toMatchObject({
      basis: 'step', names: ['program'], tools: [{ name: 'program' }],
    })
    expect(await provider.query('searchTools', { query: 'read' }, { agent, signal, toolStep }))
      .toEqual({ total: 0, results: [], nextOffset: null })
    await ctx.fiber.dispose()
  })

  it('ranks task keywords and exact names, pages matches and rejects missing evidence', async () => {
    const ctx = await host()
    await ctx.plugin(DynamicCordisRunnerService, {})
    const agent = { ctx } as Agent
    const signal = new AbortController().signal
    for (const name of ['read', 'read_a', 'read_b', 'read_c', 'read_d', 'read_e']) {
      ctx.tools.register(defineTool({
        name, description: 'Internal fixture description.', parameters: {},
        discovery: { summary: 'Read a document.', keywords: ['读取', '文档'] },
        output: { schema: { type: 'string' }, render: (_args, value) => [{ type: 'text', text: value }] },
        execute: () => { throw new Error('search invoked a candidate') },
      }))
    }
    const step = ToolStep.capture(ctx.tools, agent)
    const search = (query: string, offset = 0) => ctx.cordisInspect.query('host', 'Tool', 'searchTools', { query, offset }, agent, signal, step)
    expect(await search('读取文档')).toMatchObject({ total: 6, nextOffset: 5 })
    expect(await search('READ', 5)).toEqual({
      total: 6, nextOffset: null, results: [{ name: 'read_e', status: 'direct', summary: 'Read a document.' }],
    })
    expect(await search('READ_E')).toHaveProperty('results.0.name', 'read_e')
    expect(await search('unrelated')).toEqual({ total: 0, nextOffset: null, results: [] })
    for (const query of [' ', '!', 'a'.repeat(257)]) await expect(search(query)).rejects.toMatchObject({ code: 'INSPECT_INVALID_INPUT' })
    await expect(search('read', -1)).rejects.toMatchObject({ code: 'INSPECT_INVALID_INPUT' })
    await expect(ctx.cordisInspect.query('host', 'Tool', 'searchTools', { query: 'read' }, agent, signal))
      .rejects.toMatchObject({ code: 'INSPECT_TARGET_NOT_FOUND' })
    await ctx.fiber.dispose()
  })

  it('matches each task field once alongside legacy terms without returning the vocabulary', async () => {
    const ctx = await host()
    await ctx.plugin(DynamicCordisRunnerService, {})
    const agent = { ctx } as Agent
    const signal = new AbortController().signal
    for (const name of ['alpha', 'beta']) {
      ctx.tools.register(defineTool({
        name, description: 'Document tool.', parameters: {},
        discovery: name === 'alpha'
          ? { summary: 'First.', keywords: ['读取'] }
          : { summary: 'Second.', keywords: ['别名', '读取'], action: ['读取', '查看'], object: ['文件'], outcome: ['正文'] },
        output: { schema: { type: 'string' }, render: () => [] },
        execute: () => { throw new Error('search invoked a candidate') },
      }))
    }
    const step = ToolStep.capture(ctx.tools, agent)
    const search = (query: string) => ctx.cordisInspect.query('host', 'Tool', 'searchTools', { query }, agent, signal, step)
    for (const query of ['别名', '查看', '文件', '正文']) {
      expect(await search(query)).toEqual({
        total: 1, nextOffset: null, results: [{ name: 'beta', summary: 'Second.', status: 'direct' }],
      })
    }
    expect(await search('读取记录')).toHaveProperty('results.0.name', 'alpha')
    expect(await search('读取文件正文')).toHaveProperty('results.0.name', 'beta')
    await ctx.fiber.dispose()
  })

  it('links information sources by the live task facts and drops a replaced source', async () => {
    const ctx = await host()
    await ctx.plugin(DynamicCordisRunnerService, {})
    const agent = { ctx } as Agent
    const signal = new AbortController().signal
    const source = (name: string, fact: 'test:id' | 'test:other') => ctx.tools.register(defineTool({
      name, description: 'List records.', parameters: {},
      discovery: { summary: 'List records.', task: { result: 'IDs', provides: [fact] } },
      output: { schema: { type: 'string' }, render: () => [] },
      execute: () => { throw new Error('discovery invoked a source') },
    }))
    const remove = source('renamed', 'test:id')
    ctx.tools.register(defineTool({
      name: 'collect', description: 'Read a record.',
      parameters: { id: { type: 'string', required: true }, limit: { type: 'integer' } },
      discovery: {
        summary: 'Read a record.',
        task: { inputs: { id: 'test:id' }, result: 'Contents', verify: 'test:state' },
      },
      output: { schema: { type: 'string' }, render: () => [] },
      execute: () => { throw new Error('discovery invoked a consumer') },
    }))
    const step = ToolStep.capture(ctx.tools, agent)
    const search = (snapshot: ToolStep) =>
      ctx.cordisInspect.query('host', 'Tool', 'searchTools', { query: 'collect' }, agent, signal, snapshot)
    const task = { required: ['id'], result: 'Contents' }
    expect(await search(step)).toHaveProperty('results.0.task', {
      ...task, sources: [{ input: 'id', name: 'renamed', status: 'direct' }],
    })
    remove()
    source('renamed', 'test:other')
    expect(await search(step)).toHaveProperty('results.0.task', task)
    expect(await search(ToolStep.capture(ctx.tools, agent))).toHaveProperty('results.0.task', task)
    await ctx.fiber.dispose()
  })

  it('pins declarations across loading and removes replaced or withdrawn entries from the current step', async () => {
    const ctx = await host()
    await ctx.plugin(DynamicCordisRunnerService, {})
    const agent = { ctx } as Agent
    const signal = new AbortController().signal
    const register = (name: string) => ctx.tools.register(defineTool({
      name, description: name, parameters: {},
      output: { schema: { type: 'string' }, render: (_args, value) => [{ type: 'text', text: value }] },
      execute: () => Promise.resolve(name),
    }))
    const remove = register('read')
    const step = ToolStep.capture(ctx.tools, agent)
    await expect(ctx.cordisInspect.query('host', 'Tool', 'listTools', { namesOnly: 'yes' }, agent, signal, step))
      .rejects.toMatchObject({ code: 'INSPECT_INVALID_INPUT' })
    expect(await ctx.cordisInspect.query('host', 'Tool', 'listTools', { namesOnly: true }, agent, signal, step))
      .toEqual({ basis: 'step', names: ['read'] })
    const list = (snapshot: ToolStep) => ctx.cordisInspect.query('host', 'Tool', 'listTools', undefined, agent, signal, snapshot)
    register('later')
    expect(await list(step)).toMatchObject({ names: ['read'] })
    remove()
    expect(await list(step)).toMatchObject({ names: [], tools: [] })
    register('read')
    expect(await list(step)).toMatchObject({ names: [], tools: [] })
    expect(await ctx.cordisInspect.query('host', 'Tool', 'searchTools', { query: 'read' }, agent, signal, step))
      .toMatchObject({ total: 0 })
    expect(await list(ToolStep.capture(ctx.tools, agent))).toMatchObject({ names: ['later', 'read'] })
    await expect(list(ToolStep.capture(ctx.tools, { ctx } as Agent))).rejects.toMatchObject({ code: 'INSPECT_INVALID_INPUT' })
    const foreign = ToolStep.capture({ observationKey: {}, getAll: () => [] }, agent)
    await expect(list(foreign)).rejects.toMatchObject({ code: 'INSPECT_INVALID_INPUT' })
    await ctx.fiber.dispose()
  })

  it('reports missing step and optional sources without revealing prompt or route controls', async () => {
    const ctx = await host()
    await ctx.plugin(DynamicCordisRunnerService, {})
    const agent = Object.assign({ ctx } as Agent, {
      status: 'idle',
      session: {
        header: { agentPreset: 'example' },
        requestHeader: () => ({ config: { provider: 'a', model: 'previous', extra: 'omit-me' } }),
        requestContext: () => ({ contextWindow: 8192 }),
        toolHistory: () => ({ updates: [] }),
      },
      inbox: { nextTurn: [{ text: 'omit-me' }], nextStep: [] },
      model: { current: () => ({ provider: 'b', model: 'next' }) },
    })
    const signal = new AbortController().signal
    const query = (input?: { session: string }) => ctx.cordisInspect.query('host', 'Agent', 'overview', input, agent, signal)
    const view = await query()
    expect(view).toMatchObject({
      status: 'idle', preset: 'example',
      lastRequest: { provider: 'a', model: 'previous' }, nextSelection: { provider: 'b', model: 'next' },
      tools: { basis: 'unknown', direct: null, loadTools: null, catalog: null, pending: null },
      context: { nextTurnMessages: 1, nextStepMessages: 0, windowTokens: 8192, lastReportedInputTokens: null },
      goal: null, ownedJobs: null, subagent: { treeSlots: null, entry: null },
    })
    expect(JSON.stringify(view)).not.toContain('omit-me')
    await expect(query({ session: 'other' })).rejects.toMatchObject({ code: 'INSPECT_INVALID_INPUT' })
    await ctx.fiber.dispose()
  })

  it('reports an undeclared provider method with an error code', async () => {
    const ctx = await host()
    const signal = new AbortController().signal
    for (const provider of hostInspectProviders(ctx).filter(candidate => ['Service', 'Runtime', 'Tool', 'Agent'].includes(candidate.manifest.id))) {
      await expect(Promise.resolve().then(() => provider.query('undeclared', undefined, { agent: undefined as never, signal })))
        .rejects.toMatchObject({ name: 'InspectError', code: 'INSPECT_METHOD_NOT_FOUND' })
    }
    await ctx.fiber.dispose()
  })
})
