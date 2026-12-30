/** Optional bundles through the shipped Web Loader, live package manager, and real Agent loop. */
import { stepToolNames } from '@deepseek-ai/dsh-tool-testkit'
import { randomUUID } from 'node:crypto'
import { existsSync } from 'node:fs'
import { mkdir, mkdtemp, readFile, rm, writeFile } from 'node:fs/promises'
import { createRequire } from 'node:module'
import { tmpdir } from 'node:os'
import { join } from 'node:path'
import { fileURLToPath } from 'node:url'
import type { Context } from '@deepseek-ai/cordis'
import type { Agent, AgentHandle } from '@deepseek-ai/dsh-agent'
import type { ProfileContext } from '@deepseek-ai/dsh-app-boot'
import { brandString } from '@deepseek-ai/dsh-brand'
import { LlmAdapter, createUserMessage } from '@deepseek-ai/dsh-llm'
import type { GenerateOptions, LlmResolvedModelInfo, StreamChunk } from '@deepseek-ai/dsh-llm'
import type { SessionId } from '@deepseek-ai/dsh-session'
import type {} from '@deepseek-ai/dsh-agent-instructions'
import type {} from '@deepseek-ai/dsh-agent-preset-registry'
import type {} from '@deepseek-ai/dsh-hmr'
import type {} from '@deepseek-ai/dsh-memory-local'
import type {} from '@deepseek-ai/dsh-plugin-manager'
import type {} from '@deepseek-ai/dsh-permission-presets'
import type {} from '@deepseek-ai/dsh-tools'
import { ToolStep } from '@deepseek-ai/dsh-tools/pipeline'
import { afterAll, afterEach, beforeAll, describe, expect, it } from 'vitest'
import { textResponse, toolCallResponse } from '../../../packages/core/agent-loop/tests/mock-adapter.ts'

const root = fileURLToPath(new URL('../../..', import.meta.url))
const installAnchor = join(root, 'apps/cli/package.json')
const bundles = {
  search: '@deepseek-ai/dsh-experimental-session-search',
  ralph: '@deepseek-ai/dsh-experimental-ralph-bundle',
  terminal: '@deepseek-ai/dsh-experimental-terminal-bundle',
} as const
type Response = StreamChunk[] | ((request: GenerateOptions) => StreamChunk[])

function resultText(request: GenerateOptions, callId: string) {
  const message = request.messages.find(entry => entry.role === 'tool' && entry.toolCallId === callId)
  const block = message?.content[0]
  if (block?.type !== 'text') throw new Error(`Missing tool result for ${callId}`)
  return block.text
}

function listedRead(request: GenerateOptions, callId: string) {
  const list = JSON.parse(resultText(request, callId)) as {
    results: { tool: string; seq: number; tokens: number; view: string; lines: number; readPages: number }[]
  }
  expect(list).toMatchObject({ readPageChars: 8000, searchPageHits: 10 })
  for (const entry of list.results) {
    expect(['full', 'preview', 'matches', 'hidden']).toContain(entry.view)
    expect(Number.isSafeInteger(entry.lines) && entry.lines > 0).toBe(true)
    expect(Number.isSafeInteger(entry.readPages) && entry.readPages > 0).toBe(true)
  }
  const read = list.results.find(entry => entry.tool === 'read')
  if (!read) throw new Error(`Missing read in ${callId}`)
  return read
}

/** Only the external model is scripted; tools and child Agents use the shipped implementations. */
class BundleModel extends LlmAdapter {
  readonly requests: GenerateOptions[] = []
  readonly scripts = new Map<string, Response[]>()
  private titleNumber = 0

  override resolveModel(provider: string, model: string): Promise<LlmResolvedModelInfo> {
    return Promise.resolve({ provider, id: model, name: model })
  }

  async * stream(request: GenerateOptions): AsyncIterable<StreamChunk> {
    this.requests.push(request)
    if (request.purpose === 'session-title') {
      yield* textResponse(`Bundle title ${String(++this.titleNumber)}`)
      return
    }
    if (request.tools?.some(tool => tool.name === 'structured_output')) {
      yield* toolCallResponse(`report-${randomUUID()}`, 'structured_output', {
        status: 'complete', summary: 'OPTIONAL_RALPH_DONE', evidence: ['The scripted worker completed.'], nextSteps: [], blocker: '',
      })
      return
    }
    const response = this.scripts.get(request.sessionId ?? '')?.shift()
    if (response === undefined) throw new Error(`No scripted model response for ${String(request.sessionId)}`)
    yield* typeof response === 'function' ? response(request) : response
  }
}

describe.skipIf(!existsSync(join(root, 'apps/cli/lib/bin.js')))('Official optional bundle transitions', { retry: 0 }, () => {
  let ctx: Context
  let temporary: string
  let workspace: string
  const model = new BundleModel()
  const handles = new Set<AgentHandle>()
  const selected = new Set<string>()
  let originalEnvironment: Record<string, string | undefined> = {}

  beforeAll(async () => {
    temporary = await mkdtemp(join(tmpdir(), 'dsh-optional-bundles-'))
    workspace = join(temporary, 'workspace')
    await mkdir(workspace)
    const home = join(temporary, 'home')
    const values = {
      MISI_HOME: home, DSH_AGENTS_HOME: join(temporary, 'agents'), DSH_BUNDLED_SKILL_DIR: join(temporary, 'skills'),
      TMUX: '', TMUX_PANE: '',
    }
    originalEnvironment = Object.fromEntries(Object.keys(values).map(key => [key, process.env[key]]))
    Object.assign(process.env, values)
    const require = createRequire(import.meta.url)
    const app = require(join(root, 'packages/boot/app-boot/lib/index.js')) as typeof import('@deepseek-ai/dsh-app-boot')
    const cmdline = require(join(root, 'packages/boot/cmdline/lib/index.js')) as typeof import('@deepseek-ai/dsh-cmdline')
    const directory = join(home, 'profiles', 'web')
    app.initProfile(directory, ['@deepseek-ai/dsh-base', '@deepseek-ai/dsh-desktop-app'])
    await writeFile(join(directory, 'cordis.yml'), '[]\n')
    await writeFile(join(directory, 'cordis.patch.yml'), JSON.stringify([
      { id: 'hmr', disabled: false },
      { id: 'agent-default-model', config: { provider: 'bundle-test', model: 'scripted' } },
    ]))
    const profile = app.loadProfileDirectory('bundle-test', directory, installAnchor)
    const profileContext: ProfileContext = {
      name: 'web', dir: directory, patchPath: profile.patchPath, installAnchor, cwd: workspace, home,
      startedBundles: profile.layers.map(layer => layer.packageName), overlayPaths: [],
    }
    const resolution = await app.createRuntimeResolution({ installAnchor, home, profile })
    const listeners = new Set<() => void>()
    let ready = false
    ctx = await app.boot('bundle-test', join(directory, 'cordis.yml'), app.readProfilePatches('bundle-test', profileContext), async (owner) => {
      owner.provide('profileContext', profileContext)
      owner.provide('appReady', { onReady: (listener) => {
        if (ready) { listener(); return () => {} }
        listeners.add(listener)
        return () => { listeners.delete(listener) }
      } })
      await owner.plugin(app.PluginPackages, { resolution })
      cmdline.provideCmdline(owner, { args: ['--no-open', '--port', '0'], exit: (code) => { throw new Error(`Web command exited ${String(code)}`) } })
    })
    ready = true
    for (const listener of listeners) listener()
    listeners.clear()
    ctx.llm.registerAdapter(['bundle-test'], model)
    expect(ctx.get('hmr')).toBeDefined()
  }, 120_000)

  afterEach(async () => {
    for (const handle of handles) await handle.dispose()
    handles.clear()
    for (const name of [...selected]) {
      expect(await ctx.pluginManager.setBundleEnabled(name, false)).toMatchObject({ application: 'applied' })
      selected.delete(name)
    }
  }, 120_000)

  afterAll(async () => {
    try {
      for (const handle of handles) await handle.dispose()
      await ctx?.fiber.dispose()
    } finally {
      for (const [key, value] of Object.entries(originalEnvironment)) {
        if (value === undefined) Reflect.deleteProperty(process.env, key)
        else process.env[key] = value
      }
      if (temporary !== undefined) await rm(temporary, { recursive: true, force: true })
    }
  }, 120_000)

  async function agent(preset = 'standard', cwd = workspace): Promise<AgentHandle> {
    const handle = await ctx.agents.create({
      sessionId: brandString<SessionId>(`optional-${preset}-${randomUUID()}`), meta: { cwd, agentPreset: preset },
      agentOptions: { provider: 'bundle-test', model: 'scripted' },
      setup: scoped => ctx.agentPresets.mount(scoped, preset).then(() => undefined),
    })
    handles.add(handle)
    ctx.permissionPresets.set(handle.agent.session, 'danger-full-access')
    return handle
  }

  async function turn(owner: Agent, prompt: string, responses: Response[]): Promise<void> {
    model.scripts.set(owner.session.id, [...responses])
    owner.followup(createUserMessage({ content: [{ type: 'text', text: prompt }], source: { kind: 'user' } }))
    await owner.whenIdle()
    expect(model.scripts.get(owner.session.id)).toEqual([])
  }

  async function select(name: string, enabled: boolean): Promise<void> {
    if (enabled) selected.add(name)
    const result = await ctx.pluginManager.setBundleEnabled(name, enabled)
    if (!enabled && result.application === 'applied') selected.delete(name)
    expect(result, JSON.stringify(result)).toMatchObject({ changed: true, application: 'applied' })
  }

  /** Tools an Agent's next step can call, directly or from programs; without an Agent, the deployment root's entries. */
  const names = async (owner?: Agent): Promise<string[]> => owner === undefined
    ? ctx.tools.getAll().map(tool => tool.name).sort()
    : stepToolNames(await ctx.systemPrompt.assemble({ scope: owner, agent: owner, toolStep: ToolStep.capture(ctx.tools, owner) }))
  const toolResult = (owner: Agent, callId: string) => owner.session.deriveMessages()
    .flatMap(message => message.role === 'tool' && message.toolCallId === callId ? message.content : [])
    .flatMap(block => block.type === 'text' ? [block.text] : []).join('\n')

  it('keeps the default host and minimal tool catalogs while every optional bundle is off', async () => {
    const minimal = await agent('minimal')
    const standard = await agent()
    expect(await names()).toEqual(['team_task_create', 'team_task_get', 'team_task_list', 'team_task_update'])
    expect(await names(minimal.agent)).toEqual([process.platform === 'win32' ? 'pwsh' : 'bash', 'read_image'])
    for (const name of ['str_replace_editor', 'session_search', 'terminal_open', 'user_terminal_list', 'ralph']) expect(await names(standard.agent)).not.toContain(name)
  })

  it('answers a read query from one recorded window and recalls it after overwrite', async () => {
    const { agent: owner } = await agent('adaptive')
    const file = join(workspace, 'deploy.log')
    const lines = Array.from({ length: 1800 }, (_, i) => `INFO heartbeat ${i} ok`)
    lines[1381] = 'config=deploy-r83 | database listener disabled'
    lines[1382] = 'ERROR Connection refused | db-staging:5432 | incident=Z7L42'
    await writeFile(file, lines.join('\n'))
    let answer = ''
    await turn(owner, 'Report the database error.', [
      toolCallResponse('query-log', 'read', { file_path: file, query: 'connection REFUSED', contextLines: 1 }),
      (request) => {
        const result = request.messages.find(message => message.role === 'tool' && message.toolCallId === 'query-log')
        const block = result?.content[0]
        if (block?.type === 'text') answer = block.text
        return textResponse('DONE')
      },
    ])
    expect(answer).toContain('[Read matches #')
    expect(answer).not.toContain('INFO heartbeat 0 ok')
    const page = JSON.parse(answer.slice(answer.indexOf('\n') + 1)) as { seq: number }
    expect(page).toMatchObject({
      offset: 1, recordedLines: 1800, totalLines: 1800, nextFileLine: null, readPages: 7, searchPageHits: 10,
      hits: [{ fileLine: 1383, resultLine: 1386, excerptStartFileLine: 1382, excerpt: lines.slice(1381, 1384).join('\n') }],
    })
    await writeFile(file, 'changed')
    let recovered = ''
    await turn(owner, 'Recover the first original line.', [
      toolCallResponse('load', 'load_tools', { tools: ['context_read', 'context_list'] }),
      toolCallResponse('list-matches', 'context_list', {}),
      (request) => {
        expect(listedRead(request, 'list-matches')).toMatchObject({
          seq: page.seq, view: 'matches', lines: 1806, readPages: 7,
        })
        return toolCallResponse('original', 'context_read', { seq: page.seq, line: 4, lines: 1 })
      },
      (request) => {
        const result = request.messages.find(message => message.role === 'tool' && message.toolCallId === 'original')
        const block = result?.content[0]
        if (block?.type === 'text') recovered = block.text
        return textResponse('DONE')
      },
    ])
    expect(JSON.parse(recovered)).toEqual({ seq: page.seq, text: '1: INFO heartbeat 0 ok', nextOffset: null })
  })

  it('excludes filename and line labels from a limited read query', async () => {
    const { agent: owner } = await agent('adaptive')
    const file = join(workspace, 'needle.txt')
    await writeFile(file, 'needle\nother\nneedle')
    let result = ''
    await turn(owner, 'Check only line two.', [
      toolCallResponse('window', 'read', { file_path: file, query: 'needle', offset: 2, limit: 1 }),
      (request) => {
        const block = request.messages.find(message => message.role === 'tool' && message.toolCallId === 'window')?.content[0]
        if (block?.type === 'text') result = block.text
        return textResponse('DONE')
      },
    ])
    expect(JSON.parse(result.slice(result.indexOf('\n') + 1))).toMatchObject({
      offset: 2, recordedLines: 1, totalLines: 3, hits: [], footer: '(Showing lines 2-2 of 3. Use offset=3 to continue.)',
    })
  })

  it('previews a very large file before its first follow-up and searches the original after the file changes', async () => {
    const { agent: owner } = await agent('adaptive')
    const file = join(workspace, 'deploy.log')
    const lines = Array.from({ length: 1500 }, (_, i) => `heartbeat ${i} status ok`)
    lines[900] = 'ERROR incident=Z7L42'
    await writeFile(file, lines.join('\n'))
    let preview = ''
    await turn(owner, 'Read deployment log once.', [
      toolCallResponse('log', 'read', { file_path: file }),
      (request) => {
        const block = request.messages.find(message => message.role === 'tool' && message.toolCallId === 'log')?.content[0]
        if (block?.type === 'text') preview = block.text
        return textResponse('READY')
      },
    ])
    expect(preview).toContain('[Read preview #')
    expect(preview).toContain('heartbeat 0 status ok')
    expect(preview).toContain('heartbeat 1499 status ok')
    expect(preview).not.toContain('Z7L42')
    expect(preview.length).toBeLessThan(900)
    await writeFile(file, 'changed')
    let answer = ''
    await turn(owner, 'Find the original incident.', [
      toolCallResponse('load-find', 'load_tools', { tools: ['context_search', 'context_list'] }),
      toolCallResponse('list-preview', 'context_list', {}),
      (request) => {
        const read = listedRead(request, 'list-preview')
        expect(read).toMatchObject({ view: 'preview', lines: 1506, readPages: 6 })
        expect(read.tokens).toBeGreaterThan(0)
        const header = preview.split('\n', 1)[0]
        expect(header).toContain(`[Read preview #${read.seq}:`)
        expect(header).toContain(`Estimated ${read.tokens} tokens. Read ${read.readPages} pages at 8000 code points, search up to 10 hits/page.`)
        return toolCallResponse('find', 'context_search', { query: 'incident=' })
      },
      (request) => {
        const block = request.messages.find(message => message.role === 'tool' && message.toolCallId === 'find')?.content[0]
        if (block?.type === 'text') answer = block.text
        return textResponse('DONE')
      },
    ])
    expect(JSON.parse(answer)).toMatchObject({
      hits: [{ hidden: true, line: 904, excerpt: '901: ERROR incident=Z7L42' }], next: null,
    })
  })

  it('uses a large result reference to fold and read in one response without listing', async () => {
    const { agent: owner } = await agent('adaptive')
    const file = join(workspace, 'bulk-orders.txt')
    await writeFile(file, 'ordinary order\n'.repeat(500) + 'REFUND-501\n' + 'ordinary order\n'.repeat(30))
    let seq = 0
    let folded = false
    let recovered = ''
    await turn(owner, 'Read the large order file, keeping only the refund line.', [
      toolCallResponse('manage', 'load_tools', { tools: ['context_hide', 'context_read'] }),
      toolCallResponse('orders', 'read', { file_path: file }),
      (request) => {
        const snapshot = request.messages.findLast(message => message.source?.kind === 'runtime-context')
        const block = snapshot?.content[0]
        if (block?.type !== 'text') throw new Error('Missing runtime snapshot')
        expect(block.text).toMatch(/"tool":"read","tokens":\d+,"lines":\d+,"readPages":\d+/u)
        seq = Number(block.text.match(/"seq":(\d+),"tool":"read"/)?.[1])
        const hide = toolCallResponse('fold', 'context_hide', { seq })
        const read = toolCallResponse('recover', 'context_read', { seq, line: 504, lines: 1 })
        return [...hide.slice(0, -1), ...read.map(chunk => 'index' in chunk ? { ...chunk, index: 1 } : chunk)]
      },
      (request) => {
        const text = JSON.stringify(request.messages)
        folded = text.includes(`[Result #${seq} hidden.`) && !text.includes('ordinary order')
        const result = request.messages.find(message => message.role === 'tool' && message.toolCallId === 'recover')
        const block = result?.content[0]
        if (block?.type === 'text') recovered = block.text
        return textResponse('DONE')
      },
    ])
    expect(seq).toBeGreaterThan(0)
    expect(folded).toBe(true)
    expect(JSON.parse(recovered)).toEqual({ seq, text: '501: REFUND-501', nextOffset: null })
    let hits = ''
    await turn(owner, 'Locate the refund by keyword.', [
      toolCallResponse('enable-search', 'load_tools', { tools: ['context_search'] }),
      toolCallResponse('find-refund', 'context_search', { query: 'refund-', contextLines: 1 }),
      (request) => {
        const result = request.messages.find(message => message.role === 'tool' && message.toolCallId === 'find-refund')
        const block = result?.content[0]
        if (block?.type === 'text') hits = block.text
        return textResponse('DONE')
      },
    ])
    expect(JSON.parse(hits)).toEqual({
      hits: [{
        seq, source: 'tool', tool: 'read', hidden: true, line: 504, startLine: 503,
        excerpt: '500: ordinary order\n501: REFUND-501\n502: ordinary order',
      }],
      next: null,
    })
  })

  it('folds a listed file result and retrieves one original line in the adaptive preset', async () => {
    const { agent: owner } = await agent('adaptive')
    const file = join(workspace, 'orders.txt')
    const needle = 'ORDER-Q396-REFUND-712'
    await writeFile(file, 'order settled\n'.repeat(30) + needle + '\n' + 'order settled\n'.repeat(30))
    let seq = -1
    let line = 0
    let recovered = ''
    const observed: boolean[] = []
    await turn(owner, 'Inspect the local orders file and recover the refund line.', [
      toolCallResponse('manage', 'load_tools', { tools: ['context_list', 'context_hide', 'context_read'] }),
      toolCallResponse('orders', 'read', { file_path: file }),
      (request) => {
        const block = request.messages.at(-1)?.content[0]
        if (block?.type !== 'text') throw new Error('Missing file result')
        expect(JSON.stringify(request.messages)).not.toContain('Large results (estimated tokens)')
        line = block.text.split('\n').findIndex(text => text.includes(needle)) + 1
        return toolCallResponse('list', 'context_list', {})
      },
      (request) => {
        observed.push(JSON.stringify(request.messages).includes(needle))
        const read = listedRead(request, 'list')
        expect(read).toMatchObject({ view: 'full', lines: 67, readPages: 1 })
        seq = read.seq
        return toolCallResponse('fold', 'context_hide', { seq })
      },
      (request) => {
        observed.push(JSON.stringify(request.messages).includes(needle))
        return toolCallResponse('list-hidden', 'context_list', {})
      },
      (request) => {
        expect(listedRead(request, 'list-hidden')).toMatchObject({ seq, view: 'hidden', lines: 67, readPages: 1 })
        return toolCallResponse('recover', 'context_read', { seq, line, lines: 1 })
      },
      (request) => {
        observed.push(JSON.stringify(request.messages).includes(needle))
        const block = request.messages.at(-1)?.content[0]
        if (block?.type !== 'text') throw new Error('Missing recovered result')
        recovered = (JSON.parse(block.text) as { text: string }).text
        return textResponse('DONE')
      },
    ])
    expect(observed).toEqual([true, false, true])
    expect({ line, recovered }).toMatchInlineSnapshot(`
      {
        "line": 34,
        "recovered": "31: ORDER-Q396-REFUND-712",
      }
    `)
  })

  it('filters adaptive context by source and keeps workspace instructions visible after a rejected fold', async () => {
    const cwd = await mkdtemp(join(temporary, 'context-sources-'))
    const skill = join(cwd, '.agents', 'skills', 'release-check')
    await mkdir(skill, { recursive: true })
    const query = 'RELEASE_CHECK'
    const rule = 'RELEASE_CHECK workspace: verify the release branch.'
    await writeFile(join(cwd, 'AGENTS.md'), `${rule}\n`)
    await writeFile(join(skill, 'SKILL.md'), [
      '---', 'name: release-check', 'description: RELEASE_CHECK catalog entry', '---',
      'RELEASE_CHECK invocation: verify the release tag.', '',
    ].join('\n'))
    await ctx.memory.write({
      scope: 'project', cwd, kind: 'project', title: 'Release process',
      summary: 'RELEASE_CHECK memory entry', content: 'Verify the release checklist before publishing a build.',
    })
    const { agent: owner } = await agent('adaptive', cwd)
    const source = 'agent-instructions'
    let seq = -1
    let visible = false
    let rejected = false
    await turn(owner, '/release-check Inspect the release rules.', [
      toolCallResponse('load-context', 'load_tools', { tools: ['context_list', 'context_search', 'context_read', 'context_hide'] }),
      toolCallResponse('rules', 'context_list', { source }),
      (request) => {
        const list = JSON.parse(resultText(request, 'rules')) as { results: { seq: number }[] }
        expect(list).toMatchObject({
          results: [{ source, tool: source, view: 'full', hidden: false, canHide: false }], nextBefore: null,
        })
        seq = list.results[0]?.seq ?? -1
        return toolCallResponse('find-rule', 'context_search', { source, query })
      },
      (request) => {
        const page = JSON.parse(resultText(request, 'find-rule')) as { hits: { line: number }[] }
        expect(page).toMatchObject({ hits: [{ seq, source, tool: source, excerpt: rule }], next: null })
        return toolCallResponse('read-rule', 'context_read', { seq, line: page.hits[0]?.line, lines: 1 })
      },
      () => toolCallResponse('hide-rule', 'context_hide', { seq }),
      (request) => {
        rejected = request.messages.some(message => message.role === 'tool' && message.toolCallId === 'hide-rule' && message.isError)
        visible = request.messages.some(message => message.role === 'user' && message.source?.kind === source
          && message.content.some(block => block.type === 'text' && block.text.includes(rule)))
        return textResponse('DONE')
      },
    ])
    expect(JSON.parse(toolResult(owner, 'read-rule'))).toMatchObject({ seq, text: rule, nextOffset: null })
    expect(rejected).toBe(true)
    expect(toolResult(owner, 'hide-rule')).toContain('This context cannot be hidden.')
    expect(visible).toBe(true)

    const entries = [
      ['skill-catalog', 'RELEASE_CHECK catalog entry'],
      ['skill-invocation', 'RELEASE_CHECK invocation'],
      ['memory-baseline', 'RELEASE_CHECK memory entry'],
    ] as const
    await turn(owner, 'Check the matching skill and memory sources.', [
      ...entries.map(([kind]) => toolCallResponse(kind, 'context_search', { source: kind, query })),
      textResponse('DONE'),
    ])
    const folded: { kind: string; seq: number }[] = []
    const observed: GenerateOptions[] = []
    for (const [kind, excerpt] of entries) {
      const page = JSON.parse(toolResult(owner, kind)) as { hits: { seq: number; line: number; excerpt: string }[] }
      expect(page).toMatchObject({ hits: [{ source: kind, tool: kind }], next: null })
      const [hit] = page.hits
      if (!hit) throw new Error(`Missing ${kind} hit`)
      expect(hit.excerpt).toContain(excerpt)
      if (kind === 'skill-invocation') continue
      folded.push({ kind, seq: hit.seq })
      await turn(owner, `Fold the ${kind} and recover the matching line.`, [
        toolCallResponse(`hide-${kind}`, 'context_hide', { seq: hit.seq }),
        (request) => {
          observed.push(request)
          return toolCallResponse(`read-${kind}`, 'context_read', { seq: hit.seq, line: hit.line, lines: 1 })
        },
        textResponse('DONE'),
      ])
      const result = JSON.parse(toolResult(owner, `hide-${kind}`)) as { savedMessageTokensEstimate: number }
      expect(result.savedMessageTokensEstimate).toBeGreaterThan(0)
      expect(JSON.parse(toolResult(owner, `read-${kind}`))).toMatchObject({
        seq: hit.seq, text: hit.excerpt, nextOffset: null,
      })
    }
    await turn(owner, 'Continue the release check.', [
      (request) => {
        observed.push(request)
        return textResponse('DONE')
      },
    ])
    expect(observed).toHaveLength(3)
    for (const [index, request] of observed.entries()) {
      // Earlier tool replies retain excerpts. Only the producer messages should be folded.
      const inputs = (kind: string) => request.messages.flatMap(message =>
        message.role === 'user' && message.source?.kind === kind ? message.content : [])
      for (const item of folded.slice(0, index + 1)) {
        expect(inputs(item.kind)).toEqual([{
          type: 'text',
          text: `[Context #${item.seq} hidden. Use context_read with seq ${item.seq} to recover the original ${item.kind}.]`,
        }])
      }
      expect(inputs('skill-invocation').some(block => block.type === 'text'
        && block.text.includes('RELEASE_CHECK invocation: verify the release tag.'))).toBe(true)
    }
  })

  it('inspects live contributions and rolls back a temporary adaptive selection after restoring evidence', async () => {
    const cwd = await mkdtemp(join(temporary, 'scoped-selection-'))
    const skill = join(cwd, '.agents', 'skills', 'audit-log')
    await mkdir(skill, { recursive: true })
    await writeFile(join(skill, 'SKILL.md'), '---\nname: audit-log\ndescription: Check log evidence\n---\nHidden body.\n')
    const file = join(cwd, 'evidence.txt')
    await writeFile(file, 'line of evidence\n'.repeat(120))
    const { agent: owner } = await agent('adaptive', cwd)
    const tools = ['cordis_inspect', 'context_manage', 'context_list']
    const inspect = (id: string, input: Record<string, string>) => toolCallResponse(id, 'cordis_inspect', {
      query: { platform: 'host', provider: 'Agent', method: 'contributions', input },
    })
    const declared = (request: GenerateOptions) => request.tools?.some(tool => tool.name === 'context_manage')
    let seq = -1
    await turn(owner, 'Inspect the task tools and keep the evidence.', [
      toolCallResponse('try', 'load_tools', { action: 'preview', tools, ttlSeconds: 600 }),
      (request) => {
        expect(declared(request)).toBe(false)
        expect(JSON.parse(resultText(request, 'try'))).toMatchObject({ active: false, loadedTools: [...tools].sort() })
        return toolCallResponse('apply', 'load_tools', { action: 'apply', tools, ttlSeconds: 600 })
      },
      (request) => {
        expect(declared(request)).toBe(true)
        return inspect('routes', { kind: 'tool', name: 'context_manage' })
      },
      inspect('skill-info', { kind: 'member', name: 'skill', query: 'log evidence' }),
      inspect('selected', { kind: 'model' }),
      inspect('effects', { kind: 'effect', name: 'agent-instructions:context:workspace' }),
      toolCallResponse('verify', 'load_tools', { action: 'verify' }),
      textResponse('READY'),
    ])
    expect(JSON.parse(toolResult(owner, 'routes'))).toMatchObject({ data: { results: [{
      status: 'direct', releasable: true, registrations: [{ definitionId: 'tool-recall:tool:context_manage' }],
    }] } })
    expect(JSON.parse(toolResult(owner, 'skill-info'))).toMatchObject({ data: { results: [{ name: 'audit-log' }] } })
    expect(toolResult(owner, 'skill-info')).not.toContain('Hidden body')
    expect(JSON.parse(toolResult(owner, 'selected'))).toMatchObject({ data: { results: [{ name: 'scripted', status: 'selected' }] } })
    expect(JSON.parse(toolResult(owner, 'effects'))).toMatchObject({ data: { results: [{ status: 'installed' }] } })
    expect(JSON.parse(toolResult(owner, 'verify'))).toMatchObject({ active: true })
    await turn(owner, 'Save, compact and restore the evidence.', [
      toolCallResponse('evidence', 'read', { file_path: file }),
      toolCallResponse('directory', 'context_list', { source: 'tool' }),
      (request) => {
        seq = listedRead(request, 'directory').seq
        return toolCallResponse('save', 'context_manage', { action: 'save', name: 'evidence', seqs: [seq] })
      },
      toolCallResponse('budget', 'context_manage', { action: 'budget', maxTokens: 0 }),
      (request) => {
        expect(resultText(request, 'evidence')).not.toContain('line of evidence')
        return toolCallResponse('restore', 'context_manage', { action: 'apply', name: 'evidence' })
      },
      (request) => {
        expect(resultText(request, 'evidence')).toContain('line of evidence')
        expect(JSON.parse(resultText(request, 'restore'))).toMatchObject({ changed: [seq] })
        return toolCallResponse('undo', 'load_tools', { action: 'rollback' })
      },
      (request) => {
        expect(declared(request)).toBe(false)
        return textResponse('DONE')
      },
    ])
    expect(JSON.parse(toolResult(owner, 'undo'))).toMatchObject({ active: false })
  }, 120_000)

  it('discovers prerequisites and verification tools in the current adaptive step', async () => {
    const { agent: owner } = await agent('adaptive')
    await turn(owner, 'Load the search tools', [
      toolCallResponse('load-search', 'load_tools', { tools: ['grep', 'cordis_inspect'] }),
      textResponse('READY'),
    ])
    const inspectTask = (query: string) => ctx.cordisInspect.query('host', 'Tool', 'searchTools', { query },
      owner, new AbortController().signal, ToolStep.capture(owner.ctx.tools, owner))
    const queries = {
      jobs: '有哪些后台任务还在跑', output: '查看后台任务输出', file: '读取文件',
      history: '搜索历史对话', fork: '继承当前对话', excel: '读取 Excel',
    }
    const top = async (key: keyof typeof queries) => {
      const result = await inspectTask(queries[key]) as { results: { name: string }[] }
      return result.results[0]
    }
    expect(await top('jobs')).toMatchInlineSnapshot(`
      {
        "name": "job_list",
        "status": "loadable",
        "summary": "List your running and finished background jobs with IDs and status.",
        "task": {
          "required": [],
          "result": "A snapshot of owned jobs and their states. Output cursors stay in place.",
        },
      }
    `)
    const sources = [{ input: 'job_id', name: 'job_list', status: 'loadable' }]
    expect(await top('output')).toMatchObject({ name: 'job_output', task: { required: ['job_id'], sources } })
    const cancel = await inspectTask('job_kill')
    expect(cancel).toHaveProperty('results.0.name', 'job_kill')
    expect(cancel).toHaveProperty('results.0.task.sources', sources)
    expect(cancel).toHaveProperty('results.0.task.verifyWith', [{ name: 'job_list', status: 'loadable' }])
    expect(await top('file')).toMatchObject({
      name: 'read',
      task: { sources: [
        { input: 'file_path', name: 'grep', status: 'direct' },
        { input: 'file_path', name: 'glob', status: 'loadable' },
      ] },
    })
    expect(await inspectTask('history_read')).toHaveProperty('results.0.task.sources', [
      { input: 'checkpoint', name: 'history_search', status: 'loadable' },
    ])
    expect((await top('history'))?.name).toBe('history_search')
    expect((await top('fork'))?.name).toBe('subagent_fork')
    if (process.platform === 'win32') expect(await top('excel')).toMatchObject({
      name: 'windows_excel_read', status: 'loadable',
      task: { sources: [{ input: 'documentId', name: 'windows_office_list', status: 'loadable' }] },
    })
    const restore = owner.ctx.tools.restrict({ deny: ['job_list'] })
    try {
      const restricted = await inspectTask('job_kill')
      expect(restricted).toHaveProperty('results.0.task.required', ['job_id'])
      expect(restricted).not.toHaveProperty('results.0.task.sources')
      expect(restricted).not.toHaveProperty('results.0.task.verifyWith')
    } finally {
      restore()
    }
  }, 120_000)

  it('generates and executes the PTC SDK for the selected search bundle', async () => {
    await select(bundles.search, true)
    const coded = await agent('ptc')
    const native = await agent('cordis')
    const minimal = await agent('minimal')
    const assembly = await ctx.systemPrompt.assemble({ scope: coded.agent, toolStep: ToolStep.capture(ctx.tools, coded.agent) })
    expect(assembly.tools.map(tool => tool.name)).toEqual(['run_code'])
    expect(assembly.sections.find(section => section.name === 'tools:sdk')?.text).toContain('session_trace')
    expect(await names(native.agent)).toContain('session_search')
    expect(await names(minimal.agent)).toContain('session_search')
    await turn(coded.agent, 'Read this session lineage through run_code.', [
      toolCallResponse('ptc-search', 'run_code', {
        code: 'inspect(await tools.session_trace({}));',
        description: 'Read the current session lineage',
      }), textResponse('PTC_SEARCH_DONE'),
    ])
    expect(toolResult(coded.agent, 'ptc-search')).toContain(coded.agent.session.id)
    expect(coded.agent.session.snapshotEvents().some(event => event.type === 'tool/ptc-dispatch' && event.data.name === 'session_trace')).toBe(true)
    await select(bundles.search, false)
  })

  it('searches persisted conversation content only through the selected search bundle', async () => {
    const seed = await agent()
    await turn(seed.agent, 'Remember OPTIONAL_SEARCH_MARKER for a later session.', [textResponse('Recorded the marker.')])
    const seedId = seed.agent.session.id
    await seed.dispose()
    handles.delete(seed)
    const live = await agent()
    await turn(live.agent, 'Keep OPTIONAL_SEARCH_MARKER in this live session.', [textResponse('Live marker recorded.')])
    const otherWorkspace = join(temporary, 'other-workspace')
    await mkdir(otherWorkspace)
    const foreign = await agent('standard', otherWorkspace)
    await turn(foreign.agent, 'Keep OPTIONAL_SEARCH_MARKER in the other workspace.', [textResponse('Other marker recorded.')])
    await select(bundles.search, true)
    expect(await names(live.agent)).toContain('session_search')
    const searcher = await agent()
    await turn(searcher.agent, 'Find the previous marker in session history.', [
      toolCallResponse('search-history', 'session_search', { query: 'OPTIONAL_SEARCH_MARKER' }), textResponse('SEARCH_DONE'),
    ])
    expect(toolResult(searcher.agent, 'search-history')).toContain(seedId)
    expect(toolResult(searcher.agent, 'search-history')).toContain(live.agent.session.id)
    expect(toolResult(searcher.agent, 'search-history')).not.toContain(foreign.agent.session.id)
    expect(toolResult(searcher.agent, 'search-history')).toContain('OPTIONAL_SEARCH_MARKER')
    await select(bundles.search, false)
    expect(await names(searcher.agent)).not.toContain('session_search')
    expect(await names((await agent()).agent)).not.toContain('session_search')
    const sessionId = searcher.agent.session.id
    await searcher.dispose()
    handles.delete(searcher)
    const reopened = await ctx.agents.resume({ resumeSessionId: sessionId, setup: scoped => ctx.agentPresets.mount(scoped, 'standard').then(() => undefined) })
    handles.add(reopened)
    expect(await names(reopened.agent)).not.toContain('session_search')
  })

  it('runs and closes a real persistent terminal delivered by its bundle', async () => {
    await select(bundles.terminal, true)
    const owner = await agent()
    expect(await names(owner.agent)).toEqual(expect.arrayContaining(['terminal_open', 'user_terminal_list', 'user_terminal_read']))
    const target = join(workspace, 'terminal-output.txt')
    let terminalId: string | undefined
    const id = () => {
      if (terminalId === undefined) throw new Error('terminal_open returned no terminal id')
      return terminalId
    }
    await turn(owner.agent, 'Use a persistent terminal to retain a variable, write its value, and close the terminal.', [
      toolCallResponse('terminal-open', 'terminal_open', { type: 'shell', name: 'optional', cwd: workspace }),
      (request) => {
        terminalId = /started terminal session (pty-\d+)/.exec(JSON.stringify(request.messages))?.[1]
        return toolCallResponse('terminal-set', 'terminal_send', {
          sessionId: id(), text: process.platform === 'win32' ? "$env:DSH_OPTIONAL = 'TERMINAL_BUNDLE_OK'" : 'export DSH_OPTIONAL=TERMINAL_BUNDLE_OK',
        })
      },
      () => toolCallResponse('terminal-write', 'terminal_send', {
        sessionId: id(), text: process.platform === 'win32'
          ? `Set-Content -NoNewline -Path '${target.replaceAll("'", "''")}' -Value $env:DSH_OPTIONAL`
          : `printf '%s' "$DSH_OPTIONAL" > ${JSON.stringify(target)}`,
      }),
      () => toolCallResponse('terminal-close', 'terminal_close', { sessionId: id() }),
      textResponse('TERMINAL_DONE'),
    ])
    expect(await readFile(target, 'utf8')).toBe('TERMINAL_BUNDLE_OK')
    expect(toolResult(owner.agent, 'terminal-close')).toContain('closed terminal session')
    await select(bundles.terminal, false)
    expect(await names((await agent()).agent)).not.toContain('terminal_open')
    expect(await names((await agent()).agent)).not.toContain('user_terminal_list')
  })

  it('runs a real fresh-Agent Ralph workflow through the selected bundle', async () => {
    await select(bundles.ralph, true)
    const owner = await agent()
    await turn(owner.agent, 'The human explicitly requests one Ralph loop.', [
      toolCallResponse('ralph-run', 'ralph', { objective: 'Report completion with the structured output tool.', maxRounds: 1 }),
      textResponse('RALPH_DONE'),
    ])
    expect(toolResult(owner.agent, 'ralph-run')).toContain('Ralph worker reported completion after 1 round')
    expect(toolResult(owner.agent, 'ralph-run')).toContain('OPTIONAL_RALPH_DONE')
    expect(model.requests.some(request => request.sessionId !== owner.agent.session.id && request.tools?.some(tool => tool.name === 'structured_output'))).toBe(true)
    await select(bundles.ralph, false)
    expect(await names((await agent()).agent)).not.toContain('ralph')
  })

  it('composes all three bundles as global tools across every preset', async () => {
    for (const name of Object.values(bundles)) await select(name, true)
    let coded: Agent | undefined
    for (const preset of ['standard', 'cordis', 'ptc', 'minimal']) {
      const owner = await agent(preset)
      expect(await names(owner.agent)).toEqual(expect.arrayContaining(['session_search', 'terminal_open', 'user_terminal_read', 'ralph']))
      if (preset === 'ptc') coded = owner.agent
    }
    if (coded === undefined) throw new Error('the PTC Agent was not created')
    await turn(coded, 'Read this session lineage and list persistent terminals through one program.', [
      toolCallResponse('combined-program', 'run_code', {
        code: 'inspect(await tools.session_trace({})); inspect(await tools.user_terminal_list({}));',
        description: 'Use optional session search and terminal tools together',
      }), textResponse('COMBINED_DONE'),
    ])
    expect(toolResult(coded, 'combined-program')).toContain(coded.session.id)
    expect(coded.session.snapshotEvents().some(event => event.type === 'tool/ptc-dispatch' && event.data.name === 'user_terminal_list')).toBe(true)
    expect(await names()).toEqual(expect.arrayContaining(['session_search', 'terminal_open', 'ralph']))
    for (const name of [...Object.values(bundles)].reverse()) await select(name, false)
    expect(await names((await agent()).agent)).not.toContain('session_search')
  })
})
