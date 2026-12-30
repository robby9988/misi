/** Temporary declarations through the scoped native loader. */
import { Context } from '@deepseek-ai/cordis'
import type { Agent } from '@deepseek-ai/dsh-agent'
import { brandString } from '@deepseek-ai/dsh-brand'
import type { ToolCallId } from '@deepseek-ai/dsh-llm'
import { bindScopeParent, createScope } from '@deepseek-ai/dsh-scope'
import SessionProjectionRegistry from '@deepseek-ai/dsh-session-projection'
import SystemPrompt from '@deepseek-ai/dsh-system-prompt'
import { executeModelToolFixture } from '@deepseek-ai/dsh-tool-testkit'
import ToolRuntime, { defineTool } from '@deepseek-ai/dsh-tools'
import { ToolStep } from '@deepseek-ai/dsh-tools/pipeline'
import { afterEach, expect, it, vi } from 'vitest'
import * as NativeRoot from '../src/index.ts'

const change = { tools: ['lookup'], releaseTools: ['search'], ttlSeconds: 5 }
const verify = { action: 'verify' }
const rollback = { action: 'rollback' }

afterEach(() => { vi.useRealTimers() })

async function mount(ctx: Context) {
  await ctx.plugin(SessionProjectionRegistry)
  await ctx.plugin(SystemPrompt)
  await ctx.plugin(ToolRuntime)
  await ctx.plugin(NativeRoot, { onDemand: true })
  const agent = {} as Agent
  const other = {} as Agent
  const register = (name: string) => ctx.tools.register(defineTool({
    name, description: name, parameters: {},
    loading: { mode: 'on-demand', summary: name },
    output: { schema: { type: 'string' }, render: () => [] },
    execute: () => Promise.resolve(name),
  }))
  const remove = register('lookup')
  register('search')
  const names = (viewer = agent) => ctx.tools.getDeclarations(viewer).map(tool => tool.name)
  const call = (args: Record<string, string | string[] | number>, viewer = agent) => executeModelToolFixture(ctx, {
    name: 'load_tools', arguments: args, agent: viewer, toolStep: ToolStep.capture(ctx.tools, viewer),
    callId: brandString<ToolCallId>('select'), signal: new AbortController().signal,
  })
  expect((await call({ tools: ['search'] })).value).toEqual(['search'])
  return { agent, other, names, call, register, remove }
}

it('previews, applies and expires a batch at the exact deadline for one Agent', async ({ onTestFinished }) => {
  const ctx = new Context()
  onTestFinished(() => ctx.fiber.dispose())
  const { call, agent, names, other } = await mount(ctx)
  vi.useFakeTimers({ toFake: ['Date'], now: 1000 })
  const expected = {
    scope: 'agent', expiresAt: 6000, loadedTools: ['lookup'], releasedTools: ['search'], activeTools: ['lookup'],
  }
  const preview = await call({ action: 'preview', ...change })
  expect(preview.value).toEqual({ ...expected, action: 'preview', active: false })
  expect(preview.meta).toEqual({ temporaryTools: preview.value })
  expect(names()).toEqual(['search', 'load_tools'])
  const step = ToolStep.capture(ctx.tools, agent)
  expect((await call({ action: 'apply', ...change })).value).toEqual({ ...expected, action: 'apply', active: true })
  expect(step.declarations.map(tool => tool.name)).toEqual(['search', 'load_tools'])
  expect(names(other)).toEqual(['load_tools'])
  expect((await call(rollback, other)).value).toMatchObject({ active: false, activeTools: [] })
  vi.setSystemTime(5999)
  expect(names()).toEqual(['lookup', 'load_tools'])
  expect((await call(verify)).value).toEqual({ ...expected, action: 'verify', active: true })
  expect((await call({ action: 'apply', ...change })).error?.info?.code).toBe('INVALID_ARGS')
  vi.setSystemTime(6000)
  expect(names()).toEqual(['search', 'load_tools'])
  expect((await call(verify)).value).toMatchObject({ active: false, expiresAt: null, activeTools: ['search'] })
})

it('keeps temporary choices local while a child inherits restrictions', async ({ onTestFinished }) => {
  const ctx = new Context()
  onTestFinished(() => ctx.fiber.dispose())
  const { call, names, agent, other } = await mount(ctx)
  bindScopeParent(other, agent)
  await call({ action: 'apply', ...change })
  expect(names(other)).toEqual(['load_tools'])
  await call({ action: 'apply', tools: ['search'], ttlSeconds: 60 }, other)
  expect(names(other)).toEqual(['search', 'load_tools'])
  expect(names()).toEqual(['lookup', 'load_tools'])
  let allow!: () => void
  await ctx.plugin(Object.assign((inner: Context) => {
    allow = createScope(inner, agent).ctx.tools.restrict({ deny: ['search'] })
  }, { inject: ['tools'] }))
  expect(names(other)).toEqual(['load_tools'])
  expect((await call(verify, other)).value).toMatchObject({ activeTools: [] })
  allow()
  await call(rollback)
  expect((await call(verify, other)).value).toMatchObject({ active: true, activeTools: ['search'] })
})

it('rejects invalid batches before mutation and rolls back only outstanding changes', async ({ onTestFinished }) => {
  const ctx = new Context()
  onTestFinished(() => ctx.fiber.dispose())
  const { call, names } = await mount(ctx)
  for (const invalid of [
    { ttlSeconds: 0 }, { ttlSeconds: -1 }, { ttlSeconds: 1.5 }, { ttlSeconds: Number.MAX_SAFE_INTEGER },
    { releaseTools: ['lookup'] }, { releaseTools: ['missing'] }, { tools: [], releaseTools: [] },
    { action: 'verify' }, { action: 'release' }, { action: 'load' },
  ]) {
    expect((await call({ action: 'apply', ...change, ...invalid })).error?.info?.code).toBe('INVALID_ARGS')
    expect(names()).toEqual(['search', 'load_tools'])
  }
  await call({ action: 'apply', ...change })
  expect((await call(rollback)).value).toMatchObject({
    active: false, expiresAt: null, loadedTools: ['search'], releasedTools: ['lookup'], activeTools: ['search'],
  })
  expect((await call(rollback)).value).toMatchObject({ loadedTools: [], releasedTools: [] })
  await call({ action: 'apply', ...change })
  expect((await call({ tools: ['lookup'] })).value).toEqual([])
  expect((await call(rollback)).value).toMatchObject({ activeTools: ['lookup', 'search'] })
})

it('filters restricted tools and leaves same-name replacements inactive', async ({ onTestFinished }) => {
  const ctx = new Context()
  onTestFinished(() => ctx.fiber.dispose())
  const { call, names, agent, register, remove } = await mount(ctx)
  let allow!: () => void
  await ctx.plugin(Object.assign((inner: Context) => {
    allow = createScope(inner, agent).ctx.tools.restrict({ deny: ['lookup'] })
  }, { inject: ['tools'] }))
  expect((await call({ action: 'apply', ...change })).isError).toBe(true)
  expect(names()).toEqual(['search', 'load_tools'])
  allow()
  await call({ action: 'apply', ...change })
  expect(names()).toEqual(['lookup', 'load_tools'])
  remove()
  register('lookup')
  expect(names()).toEqual(['load_tools'])
  expect((await call(verify)).value).toMatchObject({ activeTools: [], loadedTools: [] })
  await call(rollback)
  expect(names()).toEqual(['search', 'load_tools'])
  ctx.on('tools/execute', (exec, next) => {
    if (exec.name === 'load_tools') register('extra')
    return next()
  })
  expect((await call({ action: 'apply', ...change })).error?.info?.code).toBe('UNKNOWN_TOOL')
  expect(names()).toEqual(['search', 'load_tools'])
})
