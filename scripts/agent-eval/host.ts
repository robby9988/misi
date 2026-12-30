/** Isolated, built Cordis profile for context experiments. @module */
import { randomUUID } from 'node:crypto'
import { mkdir, mkdtemp, readdir, readFile, readlink, rm, writeFile } from 'node:fs/promises'
import { createRequire } from 'node:module'
import { tmpdir } from 'node:os'
import { join, resolve } from 'node:path'
import { fileURLToPath } from 'node:url'
import type { Context } from '@deepseek-ai/cordis'
import { z } from 'zod'
import { installWorkTools, projectFiles } from './work-host.ts'
import type { Agent, AgentSetup } from '@deepseek-ai/dsh-agent'
import type { ProfileContext } from '@deepseek-ai/dsh-app-boot'
import { brandString } from '@deepseek-ai/dsh-brand'
import { createUserMessage, LlmAdapter, type GenerateOptions, type LlmResolvedModelInfo, type StreamChunk } from '@deepseek-ai/dsh-llm'
import type { SessionEvent, SessionId } from '@deepseek-ai/dsh-session'
import type {} from '@deepseek-ai/dsh-tools'
import type { HostInput, Observation, Variant } from './types.ts'

const root = fileURLToPath(new URL('../..', import.meta.url))
const installAnchor = join(root, 'apps/cli/package.json')
const provider = 'agent-eval'
const model = 'decision'
const services = new Set([
  'timer', 'llm', 'session', 'agent', 'session-query-sqlite', 'working-directory', 'session-projection',
  'sandbox-policy', 'approval', 'tools', 'system-prompt', 'agent-loop', 'fs-sandbox',
])

async function boot(home: string, workspace: string, variant: Variant, id: string, skillRoot?: string): Promise<Context> {
  const app = createRequire(import.meta.url)(join(root, 'packages/boot/app-boot/lib/index.js')) as typeof import('@deepseek-ai/dsh-app-boot')
  const dir = join(home, 'profiles', variant)
  app.initProfile(dir, ['@deepseek-ai/dsh-base', '@deepseek-ai/dsh-desktop-app'])
  const config = join(dir, 'cordis.yml')
  await writeFile(config, '[]\n')
  const profile = app.loadProfileDirectory(provider, dir, installAnchor)
  const context: ProfileContext = {
    name: variant, dir, patchPath: profile.patchPath, installAnchor, cwd: workspace, home,
    startedBundles: profile.layers.map(layer => layer.packageName), overlayPaths: [],
  }
  const patches = app.readProfilePatches(provider, context, profile)
  const entries = patches.flatMap(patch => patch.insert ?? [])
  const adaptive = entries.find(entry => entry.id === 'preset-adaptive')
  const plugin = z.object({ id: z.string(), name: z.string(), config: z.unknown().optional() })
  const { plugins } = z.object({ plugins: z.array(plugin) }).parse(adaptive?.config)
  const native = plugins.find(entry => entry.id === 'tool-registry-native')
  if (!native?.name) throw new Error('Missing adaptive tool registry')
  const nativeConfig = z.object({ onDemand: z.literal(true) }).parse(native.config)
  // Mount the selected adaptive tools above the Agent so its inherited allowlist covers the loader too.
  const enabled = new Set(services)
  if (id === 'W08') enabled.add('jobs')
  if (id === 'W11') {
    enabled.add('session-persistence-jsonl')
    enabled.add('session-checkpoint-policy')
  }
  if (skillRoot) enabled.add('skill')
  const selected = patches.filter(patch => patch.insert?.some(entry => entry.id === 'agent-loop'))
    .map(patch => ({ ...patch, insert: (patch.insert ?? []).filter(entry => enabled.has(entry.id)) }))
  const taskPlugins = []
  if (skillRoot) {
    const filesystem = plugins.find(entry => entry.id === 'skill-filesystem')
    const loader = plugins.find(entry => entry.id === 'tool-skill')
    if (!filesystem || !loader) throw new Error('Missing adaptive skill plugins')
    taskPlugins.push(
      { id: filesystem.id, name: filesystem.name, config: { includeDefaultRoots: false, customSkillDirs: [skillRoot], watch: false } },
      { id: loader.id, name: loader.name },
    )
  } else {
    const compaction = plugins.find(entry => entry.id === 'compaction')
    const children = z.array(plugin).parse(compaction?.config)
    const recall = children.find(entry => entry.id === 'tool-recall')
    const fs = plugins.find(entry => entry.id === 'tool-fs')
    if (!recall?.name || !fs?.name) throw new Error('Missing adaptive profile plugins')
    const recallConfig = z.object({
      manageContext: z.literal(true), referenceThreshold: z.int(), previewReadThreshold: z.int().positive(),
    }).parse(recall.config)
    taskPlugins.push(
      { id: 'tool-fs', name: fs.name, config: {
        readQuery: variant === 'B' || variant === 'D', readImage: false, edit: false, write: false,
      } },
      { id: 'tool-recall', name: recall.name, config: {
        ...recallConfig, previewReadThreshold: variant === 'C' || variant === 'D' ? recallConfig.previewReadThreshold : 0,
      } },
    )
  }
  const resolution = await app.createRuntimeResolution({ installAnchor, home, profile })
  return app.boot(provider, config, [
    ...selected,
    ...id === 'W11' ? [{ id: 'session-persistence-jsonl', config: { root: join(home, 'sessions') } }] : [],
    { id: 'sandbox-policy', config: { mode: 'read-only', workspaceRoot: workspace } },
    { id: 'approval', config: { policy: 'never' } },
    { id: 'fs-sandbox', config: { cwd: workspace } },
    { insert: [
      { id: 'tool-registry-native', name: native.name, config: { ...nativeConfig, initialTools: [skillRoot ? 'skill' : 'read'] } },
      ...taskPlugins,
    ] },
  ], async (owner) => {
    owner.provide('profileContext', context)
    await owner.plugin(app.PluginPackages, { resolution })
  })
}

type Evidence = Observation['tools'][number]

class DecisionModel extends LlmAdapter {
  phase = 0
  failure?: { cause: unknown }
  readonly pending = new Map<string, Evidence>()
  readonly calls = new Map<number, { name: string; args: string }>()
  restoreRead?: () => void

  constructor(readonly input: HostInput, public agent: Agent, readonly result: Observation) {
    super()
  }

  override resolveModel(provider: string, model: string): Promise<LlmResolvedModelInfo> {
    return Promise.resolve({ provider, id: model, name: model })
  }

  collect(event: SessionEvent): void {
    if (event.type === 'tool/call') {
      this.calls.set(event.seq, { name: event.data.name, args: event.data.arguments })
      if (event.data.name === 'skill') this.result.skillEvidence?.calls.push(event.data.arguments)
    }
    if (event.type === 'tool/result') {
      // A preview cites another result. Only a result citing a call records a new invocation.
      const source = event.sourceEventSeqs?.[0]
      const call = source === undefined ? undefined : this.calls.get(source)
      if (!call) return
      const { name } = call
      const message = event.data.message
      const item = { name, error: message.isError === true, seq: event.seq, phase: this.phase }
      this.result.tools.push(item)
      this.result.work?.actions.push({ ...item, args: call.args, callId: message.toolCallId })
      this.pending.set(message.toolCallId, item)
    }
    if (event.type === 'assistant/message') {
      this.result.answers[this.phase] = event.data.message.content.flatMap(block => block.type === 'text' ? [block.text] : []).join('')
    }
  }

  async * stream(request: GenerateOptions): AsyncIterable<StreamChunk> {
    try {
      for (const message of request.messages.toReversed()) {
        if (message.role !== 'tool') continue
        const item = this.pending.get(message.toolCallId)
        if (!item) continue
        item.text = message.content.flatMap(block => block.type === 'text' ? [block.text] : []).join('\n')
        this.pending.delete(message.toolCallId)
      }
      const signal = request.signal ? AbortSignal.any([this.input.signal, request.signal]) : this.input.signal
      signal.throwIfAborted()
      this.result.requests++
      if (this.input.scenario.skills && this.result.requests === 1) {
        const text = request.messages.flatMap(message => message.content.flatMap(block => block.type === 'text' ? [block.text] : []))
        this.result.skillEvidence = {
          initialText: [request.system, ...text].join('\n'),
          declared: request.tools?.some(tool => tool.name === 'skill') ?? false,
          calls: [],
        }
      }
      const chunks = await this.input.decide({ phase: this.phase, request, signal })
      signal.throwIfAborted()
      // Each step has already captured its declarations when the adapter is called.
      if (['T10', 'W09'].includes(this.input.scenario.id)) {
        if (this.result.requests === 1) this.restoreRead = this.agent.ctx.tools.restrict({ deny: ['read'] })
        if (this.result.requests === 2) this.restoreRead?.()
      }
      const usage = chunks.findLast(chunk => chunk.type === 'usage')?.usage
      for (const key of ['inputTokens', 'outputTokens'] as const) {
        const total = this.result[key]
        this.result[key] = total === null || usage?.[key] === undefined ? null : total + usage[key]
      }
      yield* chunks
    } catch (cause) {
      this.failure = { cause }
      throw new Error('Agent evaluation decision failed')
    }
  }
}

async function snapshot(workspace: string): Promise<Map<string, string>> {
  const files = new Map<string, string>()
  for (const path of await readdir(workspace, { recursive: true, withFileTypes: true })) {
    const file = join(path.parentPath, path.name)
    const key = file.slice(workspace.length + 1)
    if (path.isFile()) files.set(key, 'file:' + (await readFile(file)).toString('base64'))
    else if (path.isSymbolicLink()) files.set(key, 'link:' + await readlink(file))
    else files.set(key, 'directory')
  }
  return files
}

async function evaluate(ctx: Context, workspace: string, input: HostInput): Promise<Observation> {
  const { scenario, signal } = input
  const sessionId = brandString<SessionId>(randomUUID())
  const result: Observation = { answers: [], changes: [], tools: [], requests: 0, inputTokens: 0, outputTokens: 0, sessionId }
  const file = join(workspace, 'deploy.log')
  const allow = new Set(scenario.skills ? ['skill'] : ['read', 'load_tools', 'context_list', 'context_hide', 'context_read', 'context_search'])
  if (input.management && !scenario.skills) allow.add('context_manage')
  if (scenario.id === 'T09') allow.delete('context_search')
  const inherited = [...allow]
  const fixture = scenario.work
  if (fixture) {
    result.work = { actions: [], snapshots: [], resumed: false, overlap: false }
    allow.add('work_write')
    allow.add('work_check')
    if (scenario.id === 'W08') {
      allow.add('work_start')
      allow.add('work_wait')
    }
  }
  const setup: AgentSetup = async (scoped, owner) => {
    scoped.tools.restrict({ allow: inherited })
    const evidence = result.work
    if (fixture && evidence) {
      const background = scenario.id === 'W08'
      await scoped.plugin({
        inject: background ? ['tools', 'jobs'] : ['tools'],
        apply(local: Context) { installWorkTools(local, owner, workspace, fixture, evidence, background) },
      })
    }
    scoped.tools.guard(({ name, arguments: args }) => {
      if (!allow.has(name)) return 'Tool unavailable in this experiment'
      if (name !== 'read') return
      if (!args || typeof args !== 'object' || !('file_path' in args) || typeof args.file_path !== 'string'
        || (fixture ? !Object.hasOwn(fixture.initial, args.file_path) : resolve(workspace, args.file_path) !== file)) {
        return fixture ? 'Only task files are available' : 'Only deploy.log is available'
      }
    })
  }
  let handle = await ctx.agents.create({ sessionId, meta: { cwd: workspace }, agentOptions: { provider, model }, setup })
  let { agent } = handle
  const cancel = () => { agent.cancel({ kind: 'user' }) }
  try {
    const adapter = new DecisionModel(input, agent, result)
    ctx.on('session/event', (session, event) => {
      if (session === agent.session) adapter.collect(event)
    })
    ctx.llm.registerAdapter([provider], adapter)
    signal.addEventListener('abort', cancel, { once: true })
    const changed = new Set<string>()
    for (const [phase, prompt] of scenario.prompts.entries()) {
      signal.throwIfAborted()
      if (phase === 1 && scenario.id === 'W11' && result.work) {
        await ctx.sessions.flush(agent.session)
        await handle.dispose()
        handle = await ctx.agents.resume({ resumeSessionId: sessionId, agentOptions: { provider, model }, setup })
        agent = handle.agent
        adapter.agent = agent
        result.work.resumed = true
      }
      adapter.phase = phase
      result.answers.push('')
      const contents = scenario.files[phase]
      if (contents !== undefined) await writeFile(file, contents)
      const before = await snapshot(workspace)
      signal.throwIfAborted()
      const text = input.management === 'prompted' && !scenario.skills
        ? prompt + '\n如有助于完成任务，可加载 context_manage 管理已读取的上下文。保留原有的答案格式。'
        : prompt
      agent.followup(createUserMessage({ content: [{ type: 'text', text }], source: { kind: 'user' } }))
      await agent.whenIdle()
      signal.throwIfAborted()
      if (adapter.failure) throw adapter.failure.cause
      if (fixture && result.work) result.work.snapshots.push(await projectFiles(workspace, fixture))
      const after = await snapshot(workspace)
      for (const key of new Set([...before.keys(), ...after.keys()])) {
        if (before.get(key) !== after.get(key)) changed.add(key)
      }
    }
    result.changes = [...changed].sort()
    return result
  } finally {
    signal.removeEventListener('abort', cancel)
    await handle.dispose()
  }
}

/**
 * Run one scenario in a fresh profile and capture model-visible evidence.
 * @param input Scenario, feature combination, cancellation signal and model decisions.
 * @returns Per-turn answers, observed tool results, workspace changes and usage.
 */
export async function runHost(input: HostInput): Promise<Observation> {
  input.signal.throwIfAborted()
  const temporary = await mkdtemp(join(tmpdir(), 'dsh-agent-eval-'))
  try {
    const workspace = join(temporary, 'workspace')
    await mkdir(workspace)
    const skillRoot = join(workspace, 'skills')
    for (const { name, description, body } of input.scenario.skills ?? []) {
      const directory = join(skillRoot, name)
      await mkdir(directory, { recursive: true })
      await writeFile(join(directory, 'SKILL.md'), `---\nname: ${name}\ndescription: ${description}\n---\n${body}\n`)
    }
    for (const [name, text] of Object.entries(input.scenario.work?.initial ?? {})) {
      if (!/^[a-zA-Z0-9_-][a-zA-Z0-9_.-]*$/u.test(name)) throw new Error('Invalid task filename')
      await writeFile(join(workspace, name), text, { flag: 'wx' })
    }
    const ctx = await boot(join(temporary, 'home'), workspace, input.variant, input.scenario.id, input.scenario.skills ? skillRoot : undefined)
    try {
      return await evaluate(ctx, workspace, input)
    } finally {
      await ctx.fiber.dispose()
    }
  } finally {
    await rm(temporary, { recursive: true, force: true })
  }
}
