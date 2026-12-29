import { executeToolFixture } from '@deepseek-ai/dsh-tool-testkit'
import * as NativeToolRegistry from '@deepseek-ai/dsh-tool-registry-native'
import { unsupportedModel } from '@deepseek-ai/dsh-agent-loop-testkit'
import { describe, expect, it, onTestFinished, vi } from 'vitest'
import { Context } from '@deepseek-ai/cordis'
import AgentRegistry, { type Agent } from '@deepseek-ai/dsh-agent'
import A2UIService from '@deepseek-ai/dsh-a2ui'
import { brandString } from '@deepseek-ai/dsh-brand'
import type { ToolCallId } from '@deepseek-ai/dsh-llm'
import { Session, type SessionId, SESSION_FORMAT_VERSION } from '@deepseek-ai/dsh-session'
import SessionProjectionRegistry from '@deepseek-ai/dsh-session-projection'
import SystemPrompt from '@deepseek-ai/dsh-system-prompt'
import ToolRuntime from '@deepseek-ai/dsh-tools'
import { BUILTIN_A2UI_COMPONENTS, evaluateDynamicValue, type A2UISurfaceId } from '@deepseek-ai/dsh-util-a2ui-protocol'
import * as toolA2ui from '../src/index.ts'
import { calculations, samples } from './quality-cases.ts'

const tree = { type: 'Column', children: [{ type: 'Button', action: { kind: 'event', name: 'submit' } }] }
const flat = { root: 'r0', components: [{ id: 'r0', type: 'Column' }] }

function surfaceIdOf(id: string): A2UISurfaceId {
  return brandString<A2UISurfaceId>(id)
}

async function setup(config: toolA2ui.Config = {}) {
  const ctx = new Context()
  await ctx.plugin(SessionProjectionRegistry)
  await ctx.plugin(AgentRegistry)
  await ctx.plugin(SystemPrompt)
  await ctx.plugin(ToolRuntime)
  await ctx.plugin(NativeToolRegistry)
  await ctx.plugin(A2UIService)
  await ctx.plugin(toolA2ui, config)
  return ctx
}

function stubAgent(id: string): Agent {
  const agentId = brandString<SessionId>(id)
  const agent: Agent = {
    id: agentId,
    options: {},
    session: Session.create(agentId, [], {
      version: SESSION_FORMAT_VERSION, id: agentId, createdAt: 0, isSeeded: false, delegationDepth: 0,
    }),
    model: unsupportedModel(),
    inbox: {
      nextTurn: [], nextStep: [], clear() {}, append() {}, prepend() {},
      replace: () => false, remove: () => false, splice: () => [],
    },
    status: 'idle',
    ctx: new Context(),
    send() {}, followup() {}, steer() {}, inject() {}, cancel() {},
    runMaintenance: task => task(new AbortController().signal),
    whenIdle: () => Promise.resolve(),
  }
  return agent
}

async function liveAgent(ctx: Context, id: string): Promise<Agent> {
  const agent = stubAgent(id)
  ctx.agents.enter(agent)
  agent.session.append('turn/start', { turn: 1 })
  agent.session.append('step/start', { turn: 1, step: 2 })
  return agent
}

function callId(id: string): ToolCallId {
  return brandString<ToolCallId>(id)
}

describe('offline surface quality', () => {
  async function scenario() {
    const ctx = await setup()
    onTestFinished(() => ctx.fiber.dispose())
    const agent = await liveAgent(ctx, 'quality')
    let sequence = 0
    const surfaceId = 'panel'
    return {
      surface: () => ctx.a2ui.getSurface(agent.session, surfaceIdOf(surfaceId)),
      render: (tree: unknown, dataModel: Record<string, unknown> = {}) => invoke('render_ui', { title: 'Panel', tree, dataModel }),
      update: (changes: Record<string, unknown>) => invoke('update_ui', changes),
    }

    function invoke(name: string, fields: Record<string, unknown>) {
      return executeToolFixture(ctx, {
        agent, name, signal: new AbortController().signal,
        callId: callId('quality-' + String(++sequence)),
        arguments: { surfaceId, ...fields },
      })
    }
  }

  it('accepts examples for every built-in component and preserves nested expressions', async () => {
    const panel = await scenario()
    const children = [
      ...samples.map(sample => sample.tree),
      { type: 'Row', children: [{ type: 'Grid', props: { columns: 2 } }] },
      { type: 'Section', props: { open: true, title: 'Summary' } },
      { type: 'Divider', props: { label: 'Details' } },
      { type: 'Tabs', props: { tabs: [{ key: 'a' }] }, children: [{ type: 'Text', props: { text: 'A' } }] },
      { type: 'Modal', props: { bind: '/open' } },
      { type: 'List', props: { itemsPath: '/items' }, children: [{ type: 'Text', props: { text: { path: './name' } } }] },
      { type: 'Markdown', props: { content: '**Ready**' } },
      { type: 'Status', props: { state: 'done', label: 'Ready' } },
      { type: 'Code', props: { code: '42', language: 'js' } },
      { type: 'Diff', props: { path: 'file', oldText: 'a', newText: 'b' } },
      { type: 'Json', props: { value: { items: [] } } },
      { type: 'Callout', props: { message: 'Ready', tone: 'success' } },
      { type: 'ChoicePicker', props: { bind: '/pick', options: [{ value: { path: '/id' } }] } },
      { type: 'DateTimeInput', props: { bind: '/day', mode: 'date' } },
    ]
    const result = await panel.render({ type: 'Column', children }, { items: [{ name: 'A' }], id: 'a' })
    expect(result.isError).toBe(false)
    expect(new Set(panel.surface()?.components.map(node => node.type))).toEqual(new Set(BUILTIN_A2UI_COMPONENTS))
  })

  it('leaves same-name components in another catalog to their owner on both calls', async () => {
    const ctx = await setup()
    onTestFinished(() => ctx.fiber.dispose())
    const agent = await liveAgent(ctx, 'custom')
    const catalogId = 'custom'
    const dispose = ctx.a2ui.registerCatalog({ id: catalogId, components: ['Table'] })
    onTestFinished(dispose)
    const surfaceId = 'custom'
    const customTree = { type: 'Table', props: { data: [1] } }
    for (const name of ['render_ui', 'update_ui']) {
      const result = await executeToolFixture(ctx, {
        agent, name, signal: new AbortController().signal, callId: callId(name),
        arguments: { surfaceId, tree: customTree, ...name === 'render_ui' ? { title: 'Data', catalogId } : {} },
      })
      expect(result.isError).toBe(false)
    }
    expect(ctx.a2ui.getSurface(agent.session, surfaceIdOf(surfaceId))).toMatchObject({ revision: 2, catalogId })
  })

  it.each(samples)('$prompt', async ({ tree, dataModel, update, expected }) => {
    const panel = await scenario()
    expect(await panel.render(tree, dataModel)).toMatchObject({ isError: false })
    if (update) expect(await panel.update(update)).toMatchObject({ isError: false })
    expect(panel.surface()).toMatchObject(expected)
  })

  it.each(calculations)('%s', async (_prompt, call, operand, first, second) => {
    const panel = await scenario()
    const value = { call, args: [{ path: '/quantity' }, operand] }
    const result = await panel.render({
      type: 'Column',
      children: [
        { type: 'NumberField', props: { bind: '/quantity' } },
        { type: 'Metric', props: { value } },
      ],
    }, { quantity: 4 })
    expect(result.isError).toBe(false)
    const surface = panel.surface()
    expect(surface?.components).toEqual(expect.arrayContaining([
      expect.objectContaining({ type: 'NumberField', props: { bind: '/quantity' } }),
      expect.objectContaining({ type: 'Metric', props: { value } }),
    ]))
    expect(evaluateDynamicValue(value, surface?.dataModel ?? {})).toBe(first)
    expect(evaluateDynamicValue(value, { quantity: 10 })).toBe(second)
  })

  it('recovers from an unknown component on the next call', async () => {
    const panel = await scenario()
    expect((await panel.render({ type: 'DataGrid' })).isError).toBe(true)
    expect(panel.surface()).toBeUndefined()
    expect((await panel.render({ type: 'Text', props: { text: 'Ready' } })).isError).toBe(false)
    expect(panel.surface()).toMatchObject({ revision: 1, components: [{ props: { text: 'Ready' } }] })
  })

  it('reports the unsupported table field before accepting corrected rows', async () => {
    const panel = await scenario()
    const result = await panel.render({ type: 'Table', props: { headers: ['Price'], data: [[12]] } })
    const expected = { components: [{ type: 'Table', props: { columns: [{ key: 'price' }], rows: [{ price: 12 }] } }] }
    expect(result.error?.info?.code).toBe('INVALID_ARGS')
    expect(result.content[0]?.type === 'text' ? result.content[0].text : '').toContain('tree.props.headers')
    expect(panel.surface()).toBeUndefined()
    expect((await panel.render({
      type: 'Table', props: { columns: [{ key: 'price' }], rows: [{ price: 12 }] },
    })).isError).toBe(false)
    expect(panel.surface()).toMatchObject(expected)
  })

  it.each([
    ['Table', { columns: [{}] }, 'columns[0].key'],
    ['Table', { rows: [12] }, 'rows[0]'],
    ['Table', { searchable: 1 }, 'searchable'],
    ['Chart', { chartType: 'pie' }, 'chartType'],
    ['Chart', { data: {} }, 'data'],
    ['Slider', { bind: 'quantity' }, 'bind'],
    ['Slider', { min: 'zero' }, 'min'],
    ['ChoicePicker', { options: [{ value: '' }] }, 'options[0].value'],
  ] as const)('rejects %s props %j without writing a revision', async (type, props, field) => {
    const panel = await scenario()
    await panel.render({ type: 'Text', props: { text: 'Ready' } })
    const result = await panel.update({ tree: { type: 'Column', children: [{ type, props }] } })
    expect(result.content[0]?.type === 'text' ? result.content[0].text : '').toContain('tree.children[0].props.' + field)
    expect(panel.surface()).toMatchObject({ revision: 1, components: [{ type: 'Text' }] })
  })

  it('checks flat props while keeping arbitrary record keys and dynamic columns', async () => {
    const panel = await scenario()
    const props = { columns: { path: '/columns' }, rows: [{ arbitrary: 9 }] }
    expect((await panel.render({ type: 'Table', props }, { columns: [{ key: 'arbitrary' }] })).isError).toBe(false)
    const result = await panel.update({ root: 'r', components: [{ id: 'r', type: 'Table', props: { data: [] } }] })
    expect(result.content[0]?.type === 'text' ? result.content[0].text : '').toContain('components[0].props.data')
    expect(panel.surface()).toMatchObject({ revision: 1, components: [{ props }] })
  })
})

describe('describe_ui', () => {
  it('lists local function signatures only on request', async () => {
    const ctx = await setup()
    onTestFinished(() => ctx.fiber.dispose())
    const result = await executeToolFixture(ctx, {
      agent: await liveAgent(ctx, 'expressions'), name: 'describe_ui', arguments: { expressions: true },
      signal: new AbortController().signal, callId: callId('help'),
    })
    expect(result.value).toContain('filterEq(records,key,value)')
    expect(result.value).toContain('if(condition,then,else)')
    expect(result.value).toContain('range(number,low,high)')
  })

  it('returns one usable example per requested type without writing a surface', async () => {
    const ctx = await setup()
    onTestFinished(() => ctx.fiber.dispose())
    const agent = await liveAgent(ctx, 'lookup')
    const lookup = (components: readonly string[]) => executeToolFixture(ctx, {
      agent, name: 'describe_ui', arguments: { components },
      signal: new AbortController().signal, callId: callId('lookup-' + String(components.length)),
    })
    expect((await lookup([])).isError).toBe(true)
    expect((await lookup(['Missing'])).isError).toBe(true)
    const selected = await lookup(['Slider', 'Table', 'Table'])
    expect(selected.value).toEqual([expect.stringMatching(/^Table\(/), expect.stringMatching(/^Slider\(/)])
    const result = await lookup(BUILTIN_A2UI_COMPONENTS)
    expect(ctx.a2ui.listSurfaces(agent.session)).toHaveLength(0)
    const content = result.content[0]
    if (content?.type !== 'text') throw new Error('Missing component help')
    const lines = content.text.split('\n')
    expect(lines).toHaveLength(BUILTIN_A2UI_COMPONENTS.length)
    for (const [index, line] of lines.entries()) {
      const example: unknown = JSON.parse(line.slice(line.indexOf(' {')))
      expect(example).toMatchObject({ type: BUILTIN_A2UI_COMPONENTS[index] })
      const rendered = await executeToolFixture(ctx, {
        agent, name: 'render_ui', arguments: { tree: example, surfaceId: 'example', title: 'Example' },
        signal: new AbortController().signal, callId: callId('example-' + String(index)),
      })
      expect(rendered.isError, line).toBe(false)
    }
  })
})

describe('plugin shape', () => {
  it('registers the surface tools with the configured defaults', async () => {
    const ctx = await setup()

    expect(ctx.tools.getAll().map(tool => tool.name).sort()).toEqual(['describe_ui', 'render_ui', 'update_ui'])
  })

  it('registers all tools when apply receives no configuration', async () => {
    const ctx = new Context()
    await ctx.plugin(SessionProjectionRegistry)
    await ctx.plugin(AgentRegistry)
    await ctx.plugin(SystemPrompt)
    await ctx.plugin(ToolRuntime)
    await ctx.plugin(NativeToolRegistry)
    await ctx.plugin(A2UIService)

    toolA2ui.apply(ctx)

    expect(ctx.tools.getAll().map(tool => tool.name).sort()).toEqual(['describe_ui', 'render_ui', 'update_ui'])
  })
})

describe('render_ui', () => {
  it('renders a nested tree and reports the default placement', async () => {
    const ctx = await setup()
    const agent = await liveAgent(ctx, 'root')

    const result = await executeToolFixture(ctx, {
      signal: new AbortController().signal,
      callId: callId('call-tree'),
      name: 'render_ui',
      arguments: { surfaceId: 'panel', title: 'Panel', tree },
      agent,
    })

    expect(result).toMatchObject({
      isError: false,
      value: { status: 'rendered', surfaceId: 'panel', placement: 'inline', componentCount: 2 },
      content: [{ type: 'text', text: 'rendered panel' }],
    })
  })

  it('renders a flat component list with every optional field', async () => {
    const ctx = await setup({ defaultPlacement: 'sidebar' })
    const agent = await liveAgent(ctx, 'root')

    const result = await executeToolFixture(ctx, {
      signal: new AbortController().signal,
      callId: callId('call-flat'),
      name: 'render_ui',
      arguments: {
        surfaceId: 'flat', title: 'Flat', placement: 'float', catalogId: 'dsh.a2ui.v1',
        root: flat.root, components: flat.components, dataModel: { draft: 'text' },
      },
      agent,
    })

    expect(result).toMatchObject({
      isError: false,
      value: { status: 'rendered', surfaceId: 'flat', placement: 'float', componentCount: 1 },
    })
    expect(ctx.a2ui.getSurface(agent.session, surfaceIdOf('flat'))?.dataModel).toEqual({ draft: 'text' })
  })

  it('reports a rejected surface as invalid arguments', async () => {
    const ctx = await setup()
    const agent = await liveAgent(ctx, 'root')

    const result = await executeToolFixture(ctx, {
      signal: new AbortController().signal,
      callId: callId('call-invalid'),
      name: 'render_ui',
      arguments: { surfaceId: 'bad id', title: '', tree: { type: 'Nope' } },
      agent,
    })

    expect(result.isError).toBe(true)
    expect(result.error?.info).toEqual({ name: 'ToolArgsError', code: 'INVALID_ARGS' })
    expect(result.content[0]?.type === 'text' ? result.content[0].text : '').toContain('surfaceId:')
  })

  it('requires a live agent', async () => {
    const ctx = await setup()

    const result = await executeToolFixture(ctx, {
      signal: new AbortController().signal,
      callId: callId('call-no-agent'),
      name: 'render_ui',
      arguments: { surfaceId: 'panel', title: 'Panel', tree },
    })

    expect(result.isError).toBe(true)
    expect(result.error?.info).toEqual({ name: 'ToolContextUnavailableError', code: 'TOOL_CONTEXT_UNAVAILABLE' })
  })

  it.each([0, 1.5, 301])('rejects the out-of-bounds timeout %s', async (timeoutSeconds) => {
    const ctx = await setup()
    const agent = await liveAgent(ctx, 'root')

    const result = await executeToolFixture(ctx, {
      signal: new AbortController().signal,
      callId: callId(`call-timeout-${String(timeoutSeconds)}`),
      name: 'render_ui',
      arguments: { surfaceId: 'panel', title: 'Panel', tree, waitForAction: true, timeoutSeconds },
      agent,
    })

    expect(result.isError).toBe(true)
    expect(result.error?.info).toEqual({ name: 'ToolArgsError', code: 'INVALID_ARGS' })
  })

  it('registers the prompt section distinguishing render_ui from ask_user_question', async () => {
    const ctx = await setup()
    const assembled = await ctx.systemPrompt.assemble({})
    const sections = assembled.sections ?? []
    expect(sections.find(section => section.name === 'tool:a2ui')?.text).toMatchSnapshot()
  })

  it('returns the dispatched action when the user acts inside the wait', async () => {
    const ctx = await setup()
    const agent = await liveAgent(ctx, 'root')
    const waiting = executeToolFixture(ctx, {
      signal: new AbortController().signal,
      callId: callId('call-action'),
      name: 'render_ui',
      arguments: { surfaceId: 'panel', title: 'Panel', tree, waitForAction: true, timeoutSeconds: 5 },
      agent,
    })

    await vi.waitFor(() => {
      expect(ctx.a2ui.getSurface(agent.session, surfaceIdOf('panel'))?.status).toBe('awaiting_action')
    })
    ctx.a2ui.dispatchAction(agent, {
      surfaceId: surfaceIdOf('panel'), actionName: 'submit', sourceComponentId: 'n1',
      context: { attempt: 1 }, dataPatches: [{ path: '/draft', value: 'typed' }],
    })

    const result = await waiting
    expect(result).toMatchObject({
      isError: false,
      value: {
        status: 'action', surfaceId: 'panel', placement: 'inline', componentCount: 2,
        action: {
          surfaceId: 'panel', actionName: 'submit', sourceComponentId: 'n1',
          context: { attempt: 1 }, dataPatches: [{ path: '/draft', value: 'typed' }],
        },
      },
    })
    expect(result.content[0]?.type === 'text' ? result.content[0].text : '').toContain('"actionName":"submit"')
  })

  it('returns the dispatched action when the wait uses the service window', async () => {
    const ctx = await setup()
    const agent = await liveAgent(ctx, 'root')
    const waiting = executeToolFixture(ctx, {
      signal: new AbortController().signal,
      callId: callId('call-default-window'),
      name: 'render_ui',
      arguments: { surfaceId: 'panel', title: 'Panel', tree, waitForAction: true },
      agent,
    })

    await vi.waitFor(() => {
      expect(ctx.a2ui.getSurface(agent.session, surfaceIdOf('panel'))?.status).toBe('awaiting_action')
    })
    ctx.a2ui.dispatchAction(agent, {
      surfaceId: surfaceIdOf('panel'), actionName: 'submit', sourceComponentId: 'n1',
    })

    expect((await waiting)).toMatchObject({ isError: false, value: { status: 'action' } })
  })

  it('reports a pending surface when the wait closes', async () => {
    const ctx = await setup()
    const agent = await liveAgent(ctx, 'root')

    const result = await executeToolFixture(ctx, {
      signal: new AbortController().signal,
      callId: callId('call-pending'),
      name: 'render_ui',
      arguments: { surfaceId: 'panel', title: 'Panel', tree, waitForAction: true, timeoutSeconds: 1 },
      agent,
    })

    expect(result).toMatchObject({ isError: false, value: { status: 'pending', surfaceId: 'panel' } })
  })

  it('fails when the wait is aborted', async () => {
    const ctx = await setup()
    const agent = await liveAgent(ctx, 'root')
    const controller = new AbortController()
    const waiting = executeToolFixture(ctx, {
      signal: controller.signal,
      callId: callId('call-abort'),
      name: 'render_ui',
      arguments: { surfaceId: 'panel', title: 'Panel', tree, waitForAction: true, timeoutSeconds: 300 },
      agent,
    })

    controller.abort()

    expect((await waiting).isError).toBe(true)
  })
})

describe('update_ui', () => {
  it('applies a replacement tree with its data changes and reports the latest revision', async () => {
    const ctx = await setup()
    const agent = await liveAgent(ctx, 'root')
    await executeToolFixture(ctx, {
      signal: new AbortController().signal,
      callId: callId('call-create'),
      name: 'render_ui',
      arguments: { surfaceId: 'panel', title: 'Panel', tree },
      agent,
    })

    const result = await executeToolFixture(ctx, {
      signal: new AbortController().signal,
      callId: callId('call-update'),
      name: 'update_ui',
      arguments: {
        surfaceId: 'panel',
        title: 'Renamed',
        placement: 'float',
        tree: { type: 'Card' },
        dataPatches: [{ path: '/draft', value: 'text' }],
        replaceDataModel: { draft: '' },
      },
      agent,
    })

    expect(result).toMatchObject({
      isError: false,
      value: { status: 'updated', surfaceId: 'panel', revision: 2, componentCount: 1 },
      content: [{ type: 'text', text: 'updated panel' }],
    })
  })

  it('upserts a flat component list and reports the latest revision', async () => {
    const ctx = await setup()
    const agent = await liveAgent(ctx, 'root')
    await executeToolFixture(ctx, {
      signal: new AbortController().signal,
      callId: callId('call-create-flat'),
      name: 'render_ui',
      arguments: { surfaceId: 'panel', title: 'Panel', tree },
      agent,
    })

    const result = await executeToolFixture(ctx, {
      signal: new AbortController().signal,
      callId: callId('call-update-flat'),
      name: 'update_ui',
      arguments: { surfaceId: 'panel', root: 'c0', components: [{ id: 'c0', type: 'Card' }] },
      agent,
    })

    expect(result).toMatchObject({
      isError: false,
      value: { status: 'updated', surfaceId: 'panel', revision: 2, componentCount: 3 },
    })
  })

  it('closes a surface with a reason', async () => {
    const ctx = await setup()
    const agent = await liveAgent(ctx, 'root')
    await executeToolFixture(ctx, {
      signal: new AbortController().signal,
      callId: callId('call-create-close'),
      name: 'render_ui',
      arguments: { surfaceId: 'panel', title: 'Panel', tree },
      agent,
    })

    const result = await executeToolFixture(ctx, {
      signal: new AbortController().signal,
      callId: callId('call-close'),
      name: 'update_ui',
      arguments: { surfaceId: 'panel', close: true, reason: 'done' },
      agent,
    })

    expect(result).toMatchObject({ isError: false, value: { status: 'closed', surfaceId: 'panel' } })
  })

  it('closes a surface without a reason', async () => {
    const ctx = await setup()
    const agent = await liveAgent(ctx, 'root')
    await executeToolFixture(ctx, {
      signal: new AbortController().signal,
      callId: callId('call-create-bare-close'),
      name: 'render_ui',
      arguments: { surfaceId: 'panel', title: 'Panel', tree },
      agent,
    })

    const result = await executeToolFixture(ctx, {
      signal: new AbortController().signal,
      callId: callId('call-bare-close'),
      name: 'update_ui',
      arguments: { surfaceId: 'panel', close: true },
      agent,
    })

    expect(result).toMatchObject({ isError: false, value: { status: 'closed', surfaceId: 'panel' } })
  })

  it('rejects closing together with other changes', async () => {
    const ctx = await setup()
    const agent = await liveAgent(ctx, 'root')

    const result = await executeToolFixture(ctx, {
      signal: new AbortController().signal,
      callId: callId('call-conflict'),
      name: 'update_ui',
      arguments: { surfaceId: 'panel', close: true, title: 'Renamed' },
      agent,
    })

    expect(result.isError).toBe(true)
    expect(result.error?.info).toEqual({ name: 'ToolArgsError', code: 'INVALID_ARGS' })
  })

  it('rejects an update that changes nothing', async () => {
    const ctx = await setup()
    const agent = await liveAgent(ctx, 'root')

    const result = await executeToolFixture(ctx, {
      signal: new AbortController().signal,
      callId: callId('call-noop'),
      name: 'update_ui',
      arguments: { surfaceId: 'panel' },
      agent,
    })

    expect(result.isError).toBe(true)
    expect(result.error?.info).toEqual({ name: 'ToolArgsError', code: 'INVALID_ARGS' })
  })

  it('reports an unknown surface as a structured failure', async () => {
    const ctx = await setup()
    const agent = await liveAgent(ctx, 'root')

    const result = await executeToolFixture(ctx, {
      signal: new AbortController().signal,
      callId: callId('call-ghost'),
      name: 'update_ui',
      arguments: { surfaceId: 'ghost', title: 'Renamed' },
      agent,
    })

    expect(result.isError).toBe(true)
    expect(result.error?.info).toEqual({ name: 'A2UIError', code: 'SURFACE_NOT_FOUND' })
  })

  it('reports a rejected update as invalid arguments', async () => {
    const ctx = await setup()
    const agent = await liveAgent(ctx, 'root')
    await executeToolFixture(ctx, {
      signal: new AbortController().signal,
      callId: callId('call-create-invalid'),
      name: 'render_ui',
      arguments: { surfaceId: 'panel', title: 'Panel', tree },
      agent,
    })

    const result = await executeToolFixture(ctx, {
      signal: new AbortController().signal,
      callId: callId('call-update-invalid'),
      name: 'update_ui',
      arguments: { surfaceId: 'panel', tree: { type: 'Nope' } },
      agent,
    })

    expect(result.isError).toBe(true)
    expect(result.error?.info).toEqual({ name: 'ToolArgsError', code: 'INVALID_ARGS' })
  })

  it('requires a live agent', async () => {
    const ctx = await setup()

    const result = await executeToolFixture(ctx, {
      signal: new AbortController().signal,
      callId: callId('call-update-no-agent'),
      name: 'update_ui',
      arguments: { surfaceId: 'panel', title: 'Renamed' },
    })

    expect(result.isError).toBe(true)
    expect(result.error?.info).toEqual({ name: 'ToolContextUnavailableError', code: 'TOOL_CONTEXT_UNAVAILABLE' })
  })

  it('uses updateSurface return value directly without a second getSurface read', async () => {
    const ctx = await setup()
    const agent = await liveAgent(ctx, 'root')
    await executeToolFixture(ctx, {
      signal: new AbortController().signal,
      callId: callId('call-create-direct'),
      name: 'render_ui',
      arguments: { surfaceId: 'panel', title: 'Panel', tree },
      agent,
    })
    const spy = vi.spyOn(ctx.a2ui, 'getSurface')
    const result = await executeToolFixture(ctx, {
      signal: new AbortController().signal,
      callId: callId('call-update-direct'),
      name: 'update_ui',
      arguments: { surfaceId: 'panel', title: 'Renamed' },
      agent,
    })
    expect(result).toMatchObject({ isError: false, value: { status: 'updated', revision: 2, componentCount: 2 } })
    // Only the internal requireSurface() lookup runs; update_ui itself does not call getSurface() again.
    expect(spy).toHaveBeenCalledTimes(1)
  })
})
