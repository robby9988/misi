import { executeDefinitionFixture, executeToolFixture } from '@deepseek-ai/dsh-tool-testkit'
import * as NativeToolRegistry from '@deepseek-ai/dsh-tool-registry-native'
import * as PtcToolRegistry from '@deepseek-ai/dsh-tool-registry-ptc'
import { mkdir, mkdtemp, readFile, realpath, rm, writeFile } from 'node:fs/promises'
import { connect } from 'node:net'
import { tmpdir } from 'node:os'
import { join } from 'node:path'
import { fileURLToPath, pathToFileURL } from 'node:url'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { Context } from '@deepseek-ai/cordis'
import Loader from '@deepseek-ai/cordis-plugin-loader'
import Include from '@deepseek-ai/cordis-plugin-include'
import BrowserUse from '@deepseek-ai/dsh-browser-use'
import SystemPrompt, { renderPrompt } from '@deepseek-ai/dsh-system-prompt'
import Tools, { type ToolDefinition, type ToolRegistry } from '@deepseek-ai/dsh-tools'
import { ToolStep } from '@deepseek-ai/dsh-tools/pipeline'
import McpResources from '@deepseek-ai/dsh-mcp-resources'
import { PtcRuntime } from '@deepseek-ai/dsh-ptc-runtime'
import { brandString } from '@deepseek-ai/dsh-brand'
import Llm, { LlmAdapter, type ToolCallId, createUserMessage } from '@deepseek-ai/dsh-llm'
import type { GenerateOptions, LlmResolvedModelInfo, StreamChunk } from '@deepseek-ai/dsh-llm'
import Sessions, { type SessionId } from '@deepseek-ai/dsh-session'
import * as JsonlSessionPersistence from '@deepseek-ai/dsh-session-persistence-jsonl'
import Agents from '@deepseek-ai/dsh-agent'
import type { Agent } from '@deepseek-ai/dsh-agent'
import AgentLoop from '@deepseek-ai/dsh-agent-loop'
import { provideWorkingDirectoryFixture } from '@deepseek-ai/dsh-agent-loop-testkit'
import LocalFileSystem from '@deepseek-ai/dsh-fs-local'
import Projections from '@deepseek-ai/dsh-session-projection'
import WorkingDirectory from '@deepseek-ai/dsh-working-directory'
import { bindScopeParent } from '@deepseek-ai/dsh-scope'
import { BrowserMcpConfig, mountSessionMcp, validateBrowserMcpConfig } from '../src/mcp.ts'

const fixture = fileURLToPath(new URL('./mcp-fixture.mjs', import.meta.url))
const roots: string[] = []
const contexts: Context[] = []
const CONNECT = 'mcp__browser-fixture__connect'
const TOOL = 'mcp__browser-fixture__visit'

afterEach(async () => {
  const disposed = await Promise.allSettled(contexts.splice(0).map(ctx => ctx.fiber.dispose()))
  const removed = await Promise.allSettled(roots.splice(0).map(root => rm(root, { recursive: true, force: true })))
  const failures: unknown[] = []
  for (const result of [...disposed, ...removed]) {
    if (result.status === 'rejected') failures.push(result.reason)
  }
  if (failures.length > 0) throw new AggregateError(failures, 'MCP fixture cleanup failed')
})

class FixtureModel extends LlmAdapter {
  requests: GenerateOptions[] = []
  override resolveModel(provider: string, model: string): Promise<LlmResolvedModelInfo> {
    return Promise.resolve({ provider, id: model, name: model, inputModalities: ['text'] })
  }
  async * stream(options: GenerateOptions): AsyncIterable<StreamChunk> {
    this.requests.push(options)
    const last = options.messages.at(-1)
    const wantsVisit = options.messages.some(message =>
      message.role === 'user' && JSON.stringify(message.content).includes('Visit'))
    const hasTool = options.tools?.some(tool => tool.name === TOOL) ?? false
    const hasConnect = options.tools?.some(tool => tool.name === CONNECT) ?? false
    const alreadyVisited = options.messages.some(message => JSON.stringify(message).includes('Visit 1: fixture'))
    if (wantsVisit && !hasTool && hasConnect && last?.role === 'user') {
      const call = { type: 'tool-call' as const, id: brandString<ToolCallId>('connect'), name: CONNECT, arguments: '{}' }
      yield { type: 'block-start', index: 0, blockType: 'tool-call' }
      yield { type: 'tool-call-delta', index: 0, id: call.id, name: call.name, argumentsDelta: call.arguments }
      yield { type: 'block-end', index: 0, block: call }
      yield { type: 'finish', reason: { kind: 'tool-calls' } }
      return
    }
    if (wantsVisit && hasTool && !alreadyVisited) {
      const call = { type: 'tool-call' as const, id: brandString<ToolCallId>('visit'), name: TOOL, arguments: '{"label":"fixture"}' }
      yield { type: 'block-start', index: 0, blockType: 'tool-call' }
      yield { type: 'tool-call-delta', index: 0, id: call.id, name: call.name, argumentsDelta: call.arguments }
      yield { type: 'block-end', index: 0, block: call }
      yield { type: 'finish', reason: { kind: 'tool-calls' } }
      return
    }
    yield { type: 'block-start', index: 0, blockType: 'text' }
    yield { type: 'text-delta', index: 0, text: 'Visited.' }
    yield { type: 'block-end', index: 0, block: { type: 'text', text: 'Visited.' } }
    yield { type: 'finish', reason: { kind: 'stop' } }
  }
}

class PresentationRuntime extends PtcRuntime {
  readonly language = 'typescript'
  readonly isolation = 'fixture'
  resolve(): never { throw new Error('Unexpected PTC execution in a presentation test') }
  run(): Promise<never> { return Promise.reject(new Error('Unexpected PTC execution in a presentation test')) }
}

interface LoadOptions {
  exclusive?: boolean
  mode?: string
  toolCallTimeoutMs?: number
  toolOrder?: string[]
  rootRegistry?: 'native' | 'ptc'
  idleTimeoutMs?: number
  maxConcurrentSessions?: number
}

async function load(options: LoadOptions = {}) {
  const {
    exclusive = false,
    mode,
    toolCallTimeoutMs,
    toolOrder,
    rootRegistry = 'native',
    idleTimeoutMs,
    maxConcurrentSessions,
  } = options
  const root = await mkdtemp(join(tmpdir(), 'dsh-browser-mcp-'))
  roots.push(root)
  const model = new FixtureModel()
  const modules = new Map<string, unknown>([
    ['browserUse', BrowserUse], ['prompt', SystemPrompt], ['tools', Tools], ['llm', Llm],
    ...rootRegistry === 'native' ? [['toolRegistry', NativeToolRegistry] as const] : [['ptcRuntime', PresentationRuntime] as const, ['toolRegistry', PtcToolRegistry] as const],
    ['sessions', Sessions], ['agents', Agents], ['loop', AgentLoop], ['projections', Projections],
    ['fs', LocalFileSystem], ['workingDirectory', WorkingDirectory],
    ['model', { inject: ['llm'], apply(ctx: Context) { ctx.effect(() => ctx.llm.registerAdapter(['fixture'], model)) } }],
    ['browser', { inject: ['browserUse', 'agents', 'tools', 'systemPrompt', 'workingDirectory'], apply(ctx: Context) {
      mountSessionMcp(ctx, {
        name: 'browser-fixture',
        exclusive,
        command: process.execPath,
        args: [fixture, root, ...mode === undefined ? [] : [mode]],
        ...toolCallTimeoutMs === undefined ? {} : { toolCallTimeoutMs, env: {} },
        ...idleTimeoutMs === undefined ? {} : { idleTimeoutMs },
        ...maxConcurrentSessions === undefined ? {} : { maxConcurrentSessions },
      })
    } }],
  ])
  const configPath = join(root, 'cordis.yml')
  await writeFile(configPath, JSON.stringify([...modules.keys()].map(name => ({ id: name, name, config: name === 'loop' ? { agents: [] } : name === 'prompt' && toolOrder !== undefined ? { toolOrder } : {} }))))
  const ctx = new Context()
  contexts.push(ctx)
  ctx.baseUrl = pathToFileURL(root).href + '/'
  await ctx.plugin(Loader)
  ctx.loader.builtins.include = Include
  ctx.loader.internal = {
    version: 'v2',
    async import(specifier: string) {
      if (!modules.has(specifier)) throw new Error(`Unexpected fixture module ${specifier}`)
      return modules.get(specifier)
    },
  } as unknown as NonNullable<typeof ctx.loader.internal>
  await ctx.loader.create({ name: 'cordis:include', config: { path: pathToFileURL(configPath).href } })
  await ctx.loader.await()
  const browser = [...ctx.loader.entries()].find(entry => entry.options.id === 'browser')!.fiber!
  return { ctx, root, model, browser }
}

async function warm(ctx: Context, agent: Agent, signal = new AbortController().signal) {
  await agent.whenIdle()
  return ctx.systemPrompt.assemble({ agent, scope: agent, signal })
}

const FOREIGN = { name: 'BrowserSessionError', code: 'BROWSER_FOREIGN_SESSION' }
const LOCKED = { name: 'BrowserSessionError', code: 'BROWSER_LOCKED' }

function execute(ctx: Context, agent: Agent, name = TOOL, signal = new AbortController().signal) {
  return executeToolFixture(ctx, { agent, name, arguments: name === TOOL ? { label: 'direct' } : {}, callId: brandString<ToolCallId>(name), signal })
}

function connectBrowser(ctx: Context, agent: Agent, signal = new AbortController().signal) {
  return execute(ctx, agent, CONNECT, signal)
}

function resource(ctx: Context, agent: Agent | undefined, name = 'read_mcp_resource', server = 'browser-fixture', callId = name) {
  return executeToolFixture(ctx, {
    ...agent === undefined ? {} : { agent }, name,
    arguments: { server, ...name === 'read_mcp_resource' ? { uri: 'browser-fixture://state' } : {} },
    callId: brandString<ToolCallId>(callId), signal: new AbortController().signal,
  })
}

function browserState(result: Awaited<ReturnType<typeof resource>>): { counter: number; pid: number } {
  expect(result.isError).toBe(false)
  const value = result.value as { contents: { text: string }[] }
  return JSON.parse(value.contents[0]!.text) as { counter: number; pid: number }
}

function registerIndependentTool(ctx: Context) {
  ctx.tools.register({
    name: 'unrelated', description: 'An independent capability.', parameters: { type: 'object' },
    output: { schema: { type: 'boolean' }, render: () => [{ type: 'text', text: 'Independent.' }] },
    execute: async () => true,
  })
}

async function events(root: string) {
  return (await readFile(join(root, 'events.ndjson'), 'utf8')).trim().split('\n').map(line => JSON.parse(line) as { event: string; pid: number; endpoint: string; name?: string; cwd?: string })
}

/** Whether the fixture process that recorded `endpoint` still runs; a later process that received its PID does not count. */
function listening(endpoint: string): Promise<boolean> {
  return new Promise((resolve, reject) => {
    const socket = connect(endpoint)
    socket.once('connect', () => {
      socket.destroy()
      resolve(true)
    })
    socket.once('error', (error: NodeJS.ErrnoException) => {
      if (error.code === 'ENOENT' || error.code === 'ECONNREFUSED') resolve(false)
      else reject(error)
    })
  })
}

async function expectEnded(root: string) {
  for (const { pid, endpoint } of (await events(root)).filter(event => event.event === 'start')) {
    expect(await listening(endpoint), `fixture process ${pid} still listens at ${endpoint}`).toBe(false)
  }
}

it('requires a browser mode and validates launch, attachment, idle, and concurrency settings', () => {
  expect(BrowserMcpConfig({ mode: 'launch' })).toEqual({ mode: 'launch', headless: true })
  expect(BrowserMcpConfig({ mode: 'launch', headless: false, executablePath: '/chromium', toolCallTimeoutMs: 12, idleTimeoutMs: 0, maxConcurrentSessions: 3 }))
    .toMatchObject({ headless: false, toolCallTimeoutMs: 12, idleTimeoutMs: 0, maxConcurrentSessions: 3 })
  expect(BrowserMcpConfig({ mode: 'attach', endpoint: 'wss://browser.example/devtools/browser/id', idleTimeoutMs: 60_000 }))
    .toMatchObject({ mode: 'attach', idleTimeoutMs: 60_000 })
  for (const invalid of [
    {},
    { mode: 'attach' },
    { mode: 'attach', endpoint: 'file:///tmp/browser' },
    { mode: 'launch', toolCallTimeoutMs: 0 },
    { mode: 'launch', executablePath: '' },
    { mode: 'launch', idleTimeoutMs: -1 },
    { mode: 'launch', idleTimeoutMs: 2_147_483_648 },
    { mode: 'launch', maxConcurrentSessions: 0 },
    { mode: 'attach', endpoint: 'http://localhost:9222', idleTimeoutMs: -1 },
  ]) {
    expect(() => BrowserMcpConfig(invalid as never)).toThrow()
  }
  for (const endpoint of ['http://localhost:bad/path', 'http://localhost trailing-junk', 'file:///tmp/browser', 'http://localhost/ ']) {
    expect(() => { validateBrowserMcpConfig({ mode: 'attach', endpoint }) }).toThrow('browser endpoint')
  }
})

it('waits for SystemPrompt and ToolRuntime before reserving the provider', async () => {
  const ctx = new Context()
  contexts.push(ctx)
  await ctx.plugin(BrowserUse)
  await ctx.plugin(Projections)
  await ctx.plugin(Agents)
  provideWorkingDirectoryFixture(ctx)
  const tools = ctx.plugin(Tools)
  const browser = ctx.plugin({
    inject: ['browserUse', 'agents', 'tools', 'systemPrompt', 'workingDirectory'],
    apply(provider: Context) {
      mountSessionMcp(provider, { name: 'browser-fixture', exclusive: true, command: process.execPath, args: [fixture] })
    },
  })
  await Promise.all([tools, browser])
  expect(ctx.get('tools')).toBeUndefined()
  expect(ctx.browserUse.providerName).toBeUndefined()
  await ctx.plugin(SystemPrompt)
  await Promise.all([tools, browser])
  expect(ctx.browserUse.providerName).toBe('browser-fixture')
})

describe('Session MCP Loader composition', () => {
  it('defers child-process spawn until first connect and retains distinct state across turns', async () => {
    const { ctx, root, model, browser } = await load({ toolCallTimeoutMs: 5000, toolOrder: [CONNECT, '<unlisted-tools>'] })
    const first = await ctx.agents.create({ sessionId: brandString<SessionId>('first'), meta: { cwd: root }, agentOptions: { provider: 'fixture', model: 'fixture' } })
    const second = await ctx.agents.create({ sessionId: brandString<SessionId>('second'), agentOptions: { provider: 'fixture', model: 'fixture' } })
    // Neither Agent has spawned a browser process at creation time.
    expect(ctx.tools.getAll()).toEqual([])
    expect(ctx.tools.getAll(first.agent).map(tool => tool.name)).toEqual([CONNECT])
    expect(ctx.tools.getAll(second.agent).map(tool => tool.name)).toEqual([CONNECT])
    await expect(readFile(join(root, 'events.ndjson'))).rejects.toMatchObject({ code: 'ENOENT' })

    // A non-browser turn never spawns a browser child process.
    second.agent.followup(createUserMessage({ content: [{ type: 'text', text: 'Answer without using the browser.' }], source: { kind: 'user' } }))
    await second.agent.whenIdle()
    await expect(readFile(join(root, 'events.ndjson'))).rejects.toMatchObject({ code: 'ENOENT' })

    // First browser turn connects lazily, discovers upstream schemas, and runs the browser tool.
    first.agent.followup(createUserMessage({ content: [{ type: 'text', text: 'Visit the fixture.' }], source: { kind: 'user' } }))
    await first.agent.whenIdle()
    expect(model.requests.at(-2)?.tools?.find(tool => tool.name === TOOL)).toMatchObject({
      description: 'Visit the fixture page.',
      parameters: { required: ['label'], additionalProperties: false },
    })
    expect(JSON.stringify(first.agent.session.snapshotEvents())).toContain('Visit 1: fixture')
    expect((await execute(ctx, first.agent)).content).toEqual([{ type: 'text', text: 'Visit 2: direct' }])

    // Calling connect again on the same Agent reuses the single live process without respawning.
    expect((await connectBrowser(ctx, first.agent)).isError).toBe(false)
    expect((await execute(ctx, first.agent)).content).toEqual([{ type: 'text', text: 'Visit 3: direct' }])

    // Second Agent acquires its own independent process only when it connects.
    expect((await connectBrowser(ctx, second.agent)).isError).toBe(false)
    expect((await execute(ctx, second.agent)).content).toEqual([{ type: 'text', text: 'Visit 1: direct' }])
    expect(ctx.tools.getAll()).toEqual([])
    expect(ctx.tools.getAll(first.agent)).toHaveLength(3)
    const initial = await events(root)
    expect(initial.filter(event => event.event === 'initialize')).toHaveLength(2)

    await first.dispose()
    expect(ctx.tools.getAll(first.agent)).toEqual([])
    const resumed = await ctx.agents.create({ sessionId: brandString<SessionId>('first') })
    expect((await connectBrowser(ctx, resumed.agent)).isError).toBe(false)
    expect((await execute(ctx, resumed.agent)).content).toEqual([{ type: 'text', text: 'Visit 1: direct' }])
    await browser.dispose()
    expect(ctx.browserUse.providerName).toBeUndefined()
    await expectEnded(root)
  })

  it('closes an idle browser MCP process after idleTimeoutMs and lets the Agent reconnect later', async () => {
    const { ctx, root } = await load({ idleTimeoutMs: 150 })
    const owner = await ctx.agents.create({ sessionId: brandString<SessionId>('idle-mcp'), meta: { cwd: root } })
    expect((await connectBrowser(ctx, owner.agent)).isError).toBe(false)
    expect((await execute(ctx, owner.agent)).content).toEqual([{ type: 'text', text: 'Visit 1: direct' }])
    const firstEndpoint = (await events(root)).find(event => event.event === 'initialize')!.endpoint

    await expect.poll(() => listening(firstEndpoint)).toBe(false)
    // Dynamic tools are removed while the lazy connect control remains available.
    expect(ctx.tools.getAll(owner.agent).map(tool => tool.name)).toEqual([CONNECT])
    expect((await execute(ctx, owner.agent)).error?.info).toEqual(FOREIGN)

    // Reconnecting spawns a fresh browser process cleanly.
    expect((await connectBrowser(ctx, owner.agent)).isError).toBe(false)
    expect((await execute(ctx, owner.agent)).content).toEqual([{ type: 'text', text: 'Visit 1: direct' }])
    expect((await events(root)).filter(event => event.event === 'initialize')).toHaveLength(2)
    await owner.dispose()
    await expectEnded(root)
  })

  it('enforces maxConcurrentSessions and admits another Agent after a session closes', async () => {
    const { ctx, root } = await load({ maxConcurrentSessions: 1 })
    const first = await ctx.agents.create({ sessionId: brandString<SessionId>('cap-first'), meta: { cwd: root } })
    const second = await ctx.agents.create({ sessionId: brandString<SessionId>('cap-second'), meta: { cwd: root } })
    expect((await connectBrowser(ctx, first.agent)).isError).toBe(false)
    expect((await connectBrowser(ctx, second.agent)).error?.info).toEqual(LOCKED)

    await first.dispose()
    expect((await connectBrowser(ctx, second.agent)).isError).toBe(false)
    expect((await execute(ctx, second.agent)).content).toEqual([{ type: 'text', text: 'Visit 1: direct' }])
    await second.dispose()
    await expectEnded(root)
  })

  it('keeps unrelated and child Sessions isolated from an exclusive attached browser and admits a later owner', async () => {
    const { ctx, root, model } = await load({ exclusive: true })
    registerIndependentTool(ctx)
    const first = await ctx.agents.create({ sessionId: brandString<SessionId>('first') })
    const second = await ctx.agents.create({ sessionId: brandString<SessionId>('second'), agentOptions: { provider: 'fixture', model: 'fixture' } })
    const child = await ctx.agents.create({
      sessionId: brandString<SessionId>('child'), agentOptions: { provider: 'fixture', model: 'fixture' },
      setup: (_inner, agent) => { bindScopeParent(agent, first.agent) },
    })

    // First connects and claims the exclusive attached browser.
    expect((await connectBrowser(ctx, first.agent)).isError).toBe(false)
    await warm(ctx, first.agent)
    expect(ctx.tools.getAll(child.agent).some(tool => tool.name === TOOL)).toBe(false)
    expect(ctx.tools.getAll(child.agent).map(tool => tool.name)).toContain(CONNECT)
    for (const { agent } of [second, child]) {
      agent.followup(createUserMessage({ content: [{ type: 'text', text: 'Answer without using the browser.' }], source: { kind: 'user' } }))
    }
    await Promise.all([second.agent.whenIdle(), child.agent.whenIdle()])
    expect(model.requests).toHaveLength(2)
    for (const { agent } of [second, child]) {
      expect(ctx.tools.getAll(agent).map(tool => tool.name).sort()).toEqual([CONNECT, 'unrelated'])
      expect((await connectBrowser(ctx, agent)).error?.info).toEqual(LOCKED)
      expect((await execute(ctx, agent)).error?.info).toEqual(FOREIGN)
      expect((await execute(ctx, agent, 'unrelated')).isError).toBe(false)
    }

    // Late tools registered on first's scope remain masked from child.
    first.agent.ctx.tools.register({
      name: 'mcp__browser-fixture__late', description: 'A newly discovered browser operation.', parameters: { type: 'object' },
      output: { schema: { type: 'boolean' }, render: () => [{ type: 'text', text: 'Late browser result.' }] },
      execute: async () => true,
    })
    expect(ctx.tools.getAll(child.agent).filter(tool => tool.name.startsWith('mcp__browser-fixture__')).map(tool => tool.name)).toEqual([CONNECT])
    expect((await execute(ctx, child.agent, 'mcp__browser-fixture__late')).error?.info).toEqual(FOREIGN)
    expect((await events(root)).filter(event => event.event === 'initialize')).toHaveLength(1)
    expect((await execute(ctx, first.agent)).isError).toBe(false)

    await first.dispose()
    // Once first releases the exclusive browser, second can now connect and use it.
    expect((await connectBrowser(ctx, second.agent)).isError).toBe(false)
    expect((await execute(ctx, second.agent)).isError).toBe(false)
    await second.dispose()
  })

  it('allows another Session to answer while attached-browser connect is pending', async () => {
    const { ctx, root, model, browser } = await load({ exclusive: true, mode: 'hold' })
    const first = await ctx.agents.create({ sessionId: brandString<SessionId>('first') })
    const connecting = connectBrowser(ctx, first.agent)
    await expect.poll(async () => (await events(root)).some(event => event.event === 'probe')).toBe(true)
    const second = await ctx.agents.create({ sessionId: brandString<SessionId>('second'), agentOptions: { provider: 'fixture', model: 'fixture' } })
    second.agent.followup(createUserMessage({ content: [{ type: 'text', text: 'Answer without using the browser.' }], source: { kind: 'user' } }))
    await second.agent.whenIdle()
    expect(model.requests).toHaveLength(1)
    expect((await events(root)).filter(event => event.event === 'start')).toHaveLength(1)
    await browser.dispose()
    expect((await connecting).isError).toBe(true)
    await expectEnded(root)
  })

  it('rolls back failed connect without breaking Agent creation and stops child on cancel or unload', async () => {
    const failed = await load({ mode: 'fail' })
    const owner = await failed.ctx.agents.create({ sessionId: brandString<SessionId>('failure'), agentOptions: { provider: 'fixture', model: 'fixture' } })
    const result = await connectBrowser(failed.ctx, owner.agent)
    expect(result.isError).toBe(true)
    expect(failed.ctx.tools.getAll(owner.agent).map(tool => tool.name)).toEqual([CONNECT])
    expect((await events(failed.root)).filter(event => event.event === 'initialize')).toHaveLength(1)
    await expectEnded(failed.root)

    const held = await load({ exclusive: true, mode: 'gate' })
    const gated = await held.ctx.agents.create({ sessionId: brandString<SessionId>('gated') })
    const controller = new AbortController()
    const pendingConnect = connectBrowser(held.ctx, gated.agent, controller.signal)
    await expect.poll(async () => (await events(held.root)).some(event => event.event === 'probe')).toBe(true)
    controller.abort(new Error('cancel browser connect'))
    expect((await pendingConnect).isError).toBe(true)
    await held.browser.dispose()
    await expectEnded(held.root)
  })

  it('does not reconnect and silently replace browser state after a process exits', async () => {
    const { ctx, root } = await load()
    const owner = await ctx.agents.create({ sessionId: brandString<SessionId>('disconnect') })
    expect((await connectBrowser(ctx, owner.agent)).isError).toBe(false)
    const serving = (await events(root)).find(event => event.event === 'initialize')!.endpoint
    await execute(ctx, owner.agent, 'mcp__browser-fixture__disconnect')
    await expect.poll(() => listening(serving)).toBe(false)
    await warm(ctx, owner.agent)
    expect((await events(root)).filter(event => event.event === 'initialize')).toHaveLength(1)
    expect((await execute(ctx, owner.agent)).isError).toBe(true)
  })

  it('keeps browser ownership exact when scopes inherit tools and lets unknown browser tools fail as unknown', async () => {
    const { ctx } = await load()
    await ctx.systemPrompt.assemble()
    const owner = await ctx.agents.create({ sessionId: brandString<SessionId>('parent') })
    const child = await ctx.agents.create({
      sessionId: brandString<SessionId>('child'),
      setup: (_inner, agent) => { bindScopeParent(agent, owner.agent) },
    })
    expect((await connectBrowser(ctx, owner.agent)).isError).toBe(false)
    registerIndependentTool(ctx)
    expect((await execute(ctx, owner.agent, 'unrelated')).content).toEqual([{ type: 'text', text: 'Independent.' }])
    expect((await connectBrowser(ctx, child.agent)).isError).toBe(false)
    expect((await execute(ctx, child.agent)).content).toEqual([{ type: 'text', text: 'Visit 1: direct' }])
    expect((await execute(ctx, child.agent, 'mcp__browser-fixture__missing')).error?.info).toEqual({ name: 'ToolNotFoundError', code: 'UNKNOWN_TOOL' })
  })

  it('denies inherited browser resources and instructions while keeping unrelated MCP servers usable', async () => {
    const { ctx, root } = await load({ exclusive: true })
    await ctx.plugin(McpResources)
    ctx.mcpResources.register('docs', { request: async () => ({ contents: [{ uri: 'docs://memo', text: 'Independent document.' }] }) })
    const parent = await ctx.agents.create({ sessionId: brandString<SessionId>('resource-parent') })
    const child = await ctx.agents.create({
      sessionId: brandString<SessionId>('resource-child'),
      setup: (_inner, agent) => { bindScopeParent(agent, parent.agent) },
    })
    expect((await connectBrowser(ctx, parent.agent)).isError).toBe(false)
    expect(renderPrompt(await warm(ctx, parent.agent))).toContain('BROWSER_FIXTURE_INSTRUCTION')
    const blocked = await warm(ctx, child.agent)
    expect(blocked.tools.some(tool => tool.name === TOOL)).toBe(false)
    expect(renderPrompt(blocked)).not.toContain('BROWSER_FIXTURE_INSTRUCTION')
    for (const name of ['list_mcp_resources', 'list_mcp_resource_templates', 'read_mcp_resource']) {
      expect((await resource(ctx, child.agent, name)).error?.info).toEqual(FOREIGN)
    }
    expect((await resource(ctx, undefined)).error?.info).toEqual({ name: 'ToolContextUnavailableError', code: 'TOOL_CONTEXT_UNAVAILABLE' })
    expect((await events(root)).filter(event => event.event === 'resource')).toEqual([])
    expect((await resource(ctx, child.agent, 'read_mcp_resource', 'docs')).value)
      .toEqual({ contents: [{ uri: 'docs://memo', text: 'Independent document.' }] })
    expect(browserState(await resource(ctx, parent.agent)).counter).toBe(0)
    await parent.dispose()
    const successor = await ctx.agents.create({ sessionId: brandString<SessionId>('resource-successor') })
    expect((await connectBrowser(ctx, successor.agent)).isError).toBe(false)
    expect(renderPrompt(await warm(ctx, successor.agent))).toContain('BROWSER_FIXTURE_INSTRUCTION')
    expect(browserState(await resource(ctx, successor.agent)).counter).toBe(0)
  })

  it('keeps a blocked child\'s browser bindings under a PTC root and still refuses foreign calls', async () => {
    const { ctx } = await load({ exclusive: true })
    await ctx.plugin(PresentationRuntime)
    const parent = await ctx.agents.create({ sessionId: brandString<SessionId>('ptc-parent') })
    expect((await connectBrowser(ctx, parent.agent)).isError).toBe(false)
    const definition = ctx.tools.get(TOOL, parent.agent)
    const parentConnect = ctx.tools.get(CONNECT, parent.agent)
    expect(definition).toBeDefined()
    expect(parentConnect).toBeDefined()
    const child = await ctx.agents.create({
      sessionId: brandString<SessionId>('ptc-child'),
      setup: (inner, agent) => {
        bindScopeParent(agent, parent.agent)
        inner.plugin(PtcToolRegistry)
      },
    })
    await child.agent.whenIdle()
    const toolStep = ToolStep.capture(ctx.tools, child.agent)
    const blocked = await ctx.systemPrompt.assemble({ agent: child.agent, scope: child.agent, toolStep })
    expect(blocked.tools.map(tool => tool.name)).toEqual(['run_code'])
    expect(blocked.sections.find(section => section.name === 'tools:sdk')?.text).toContain(TOOL)
    const refused = await executeDefinitionFixture(ctx, definition!, {
      agent: child.agent, name: TOOL, arguments: { label: 'program' }, callId: brandString<ToolCallId>('program'), signal: new AbortController().signal,
    })
    expect(refused.error?.info).toEqual(FOREIGN)
    const refusedConnect = await executeDefinitionFixture(ctx, parentConnect!, {
      agent: child.agent, name: CONNECT, arguments: {}, callId: brandString<ToolCallId>('program-connect'), signal: new AbortController().signal,
    })
    expect(refusedConnect.error?.info).toEqual(FOREIGN)
  })

  it('treats a missing root as no entries and propagates other root failures when masks refresh', async () => {
    const { ctx } = await load({ exclusive: true })
    const parent = await ctx.agents.create({ sessionId: brandString<SessionId>('rootless-parent') })
    expect((await connectBrowser(ctx, parent.agent)).isError).toBe(false)
    const rootEntry = [...ctx.loader.entries()].find(entry => entry.options.id === 'toolRegistry')!
    await rootEntry.fiber!.dispose()
    const child = await ctx.agents.create({
      sessionId: brandString<SessionId>('rootless-child'),
      setup: (_inner, agent) => { bindScopeParent(agent, parent.agent) },
    })
    expect(() => ctx.tools.getAll(child.agent)).toThrow('selected tool registry is unavailable')
    expect(() => { ctx.emit('tools/change') }).not.toThrow()

    let failing = false
    const failingRoot: ToolRegistry = {
      register: () => () => {},
      include: () => () => {},
      get: () => undefined,
      getAll: () => {
        if (failing) throw new Error('root view failed')
        return []
      },
    }
    await expect(ctx.agents.create({
      sessionId: brandString<SessionId>('failing-child'),
      setup: (inner, agent) => {
        bindScopeParent(agent, parent.agent)
        inner.tools.setRoot(failingRoot)
        failing = true
      },
    })).rejects.toThrow('root view failed')
  })

  it('refuses a parent-only browser tool to a child under a PTC deployment root', async () => {
    const { ctx } = await load({ rootRegistry: 'ptc' })
    const connectDefs: ToolDefinition[] = []
    const origRegister = Object.getOwnPropertyDescriptor(Tools.prototype, 'register')?.value as Tools['register']
    vi.spyOn(Tools.prototype, 'register').mockImplementation(function (this: Tools, def, ...rest) {
      if (def.name === CONNECT) connectDefs.push(def)
      return origRegister.call(this, def, ...rest)
    })
    const parent = await ctx.agents.create({ sessionId: brandString<SessionId>('ptc-root-parent') })
    const child = await ctx.agents.create({
      sessionId: brandString<SessionId>('ptc-root-child'),
      setup: (_inner, agent) => { bindScopeParent(agent, parent.agent) },
    })
    expect(connectDefs).toHaveLength(2)
    for (const [index, agent] of [parent.agent, child.agent].entries()) {
      const connected = await executeDefinitionFixture(ctx, connectDefs[index]!, {
        agent, name: CONNECT, arguments: {}, callId: brandString<ToolCallId>('ptc-connect'),
        signal: new AbortController().signal,
      })
      expect(connected.isError).toBe(false)
    }
    const parentOnly = vi.fn(async () => true)
    const definition: ToolDefinition = {
      name: 'mcp__browser-fixture__parent_only', description: 'A browser operation available only in the parent.', parameters: { type: 'object' },
      output: { schema: { type: 'boolean' }, render: () => [] }, execute: parentOnly,
    }
    parent.agent.ctx.tools.register(definition)
    expect(ctx.tools.getAll(child.agent).map(tool => tool.name)).toEqual(['run_code'])
    const refused = await executeDefinitionFixture(ctx, definition, {
      agent: child.agent, name: definition.name, arguments: {}, callId: brandString<ToolCallId>('parent-only'), signal: new AbortController().signal,
    })
    expect(refused.error?.info).toEqual(FOREIGN)
    expect(parentOnly).not.toHaveBeenCalled()
  })

  it('uses the child connection for resources and serializes them with browser tools', async () => {
    const { ctx } = await load()
    await ctx.plugin(McpResources)
    const parent = await ctx.agents.create({ sessionId: brandString<SessionId>('parent') })
    const child = await ctx.agents.create({
      sessionId: brandString<SessionId>('child'),
      setup: (_inner, agent) => { bindScopeParent(agent, parent.agent) },
    })
    expect((await connectBrowser(ctx, parent.agent)).isError).toBe(false)
    await execute(ctx, parent.agent)
    expect((await connectBrowser(ctx, child.agent)).isError).toBe(false)
    const parentState = browserState(await resource(ctx, parent.agent))
    const childState = browserState(await resource(ctx, child.agent))
    expect(parentState.counter).toBe(1)
    expect(childState.counter).toBe(0)
    expect(childState.pid).not.toBe(parentState.pid)
    const entered = Promise.withResolvers<undefined>()
    const release = Promise.withResolvers<undefined>()
    const started: string[] = []
    const stop = ctx.on('tools/execute', async (exec, next) => {
      if (exec.agent === child.agent) {
        started.push(exec.name)
        if (exec.callId === brandString<ToolCallId>('held-resource')) {
          entered.resolve(undefined)
          await release.promise
        }
      }
      return next()
    })
    try {
      const reading = resource(ctx, child.agent, 'read_mcp_resource', 'browser-fixture', 'held-resource')
      await entered.promise
      const visiting = execute(ctx, child.agent)
      expect((await execute(ctx, parent.agent)).isError).toBe(false)
      expect(started).toEqual(['read_mcp_resource'])
      release.resolve(undefined)
      expect(browserState(await reading).counter).toBe(0)
      expect((await visiting).isError).toBe(false)
      expect(started).toEqual(['read_mcp_resource', TOOL])
      expect(browserState(await resource(ctx, child.agent)).counter).toBe(1)
    } finally {
      release.resolve(undefined)
      stop()
    }
  })

  it('retains a live server directory and starts the resumed server in the current Session directory', async () => {
    const { ctx, root } = await load()
    await ctx.plugin(JsonlSessionPersistence, { root: join(root, 'sessions') })
    await mkdir(join(root, 'original'))
    await mkdir(join(root, 'selected'))
    const original = await realpath(join(root, 'original'))
    const selected = await realpath(join(root, 'selected'))
    const sessionId = brandString<SessionId>('browser-directory')
    const first = await ctx.agents.create({ sessionId, meta: { cwd: original } })
    expect((await connectBrowser(ctx, first.agent)).isError).toBe(false)
    expect((await execute(ctx, first.agent)).isError).toBe(false)
    const initial = await events(root)
    const firstCall = initial.findLast(event => event.event === 'call')
    expect(firstCall).toMatchObject({ cwd: original })
    const starts = initial.filter(event => event.event === 'start').length

    await ctx.workingDirectory.set(first.agent, selected)
    expect(first.agent.session.header.cwd).toBe(original)
    expect((await execute(ctx, first.agent)).isError).toBe(false)
    const changed = await events(root)
    expect(changed.findLast(event => event.event === 'call')).toMatchObject({ cwd: original, pid: firstCall?.pid })
    expect(changed.filter(event => event.event === 'start')).toHaveLength(starts)
    await first.dispose()

    const resumed = await ctx.agents.resume({ resumeSessionId: sessionId })
    expect(resumed.agent.session.header.cwd).toBe(original)
    expect((await connectBrowser(ctx, resumed.agent)).isError).toBe(false)
    expect((await execute(ctx, resumed.agent)).isError).toBe(false)
    const reopened = await events(root)
    expect(reopened.findLast(event => event.event === 'call')).toMatchObject({ cwd: selected })
    expect(reopened.filter(event => event.event === 'start').length).toBeGreaterThan(starts)
    await resumed.dispose()
  })

  it('initializes only future activations after provider reload', async () => {
    const { ctx, root, browser } = await load()
    await browser.dispose()
    const existing = await ctx.agents.create({ sessionId: brandString<SessionId>('existing') })
    await ctx.plugin({
      inject: ['browserUse', 'agents', 'tools', 'systemPrompt', 'workingDirectory'],
      apply(inner: Context) {
        mountSessionMcp(inner, { name: 'browser-fixture', exclusive: false, command: process.execPath, args: [fixture, root] })
      },
    })
    expect((await warm(ctx, existing.agent)).tools).toEqual([])
    const future = await ctx.agents.create({ sessionId: brandString<SessionId>('future') })
    expect((await warm(ctx, future.agent)).tools.map(tool => tool.name)).toEqual([CONNECT])
    expect((await connectBrowser(ctx, future.agent)).isError).toBe(false)
    expect((await execute(ctx, existing.agent)).isError).toBe(true)
    expect((await execute(ctx, future.agent)).isError).toBe(false)
  })
})
