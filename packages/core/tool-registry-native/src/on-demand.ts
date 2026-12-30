/** Per-Agent model declarations over the native registry's scope-filtered entries. @module */
import type { Context } from '@deepseek-ai/cordis'
import type { ScopeKey } from '@deepseek-ai/dsh-scope'
import { defineTool, ToolArgsError, ToolContextUnavailableError, toolDiscoverySummary } from '@deepseek-ai/dsh-tools'
import type { ToolDefinition, ToolRegistry, ToolStep } from '@deepseek-ai/dsh-tools'
import { ToolEntries } from '@deepseek-ai/dsh-tools/pipeline'

interface Catalog {
  readonly tools: readonly ToolDefinition[]
  readonly loader: ToolDefinition
}

interface TemporarySelection {
  readonly expiresAt: number
  readonly overrides: Map<ToolDefinition, boolean>
}

const toolNames = { type: 'array', items: { type: 'string' } } as const
const titles = {
  load: 'Load tools',
  release: 'Release tools',
  preview: 'Preview temporary tools',
  apply: 'Apply temporary tools',
  verify: 'Verify temporary tools',
  rollback: 'Roll back temporary tools',
}

/**
 * The host can still resolve all entries. A model step gets a stable catalog and
 * only the definitions activated for its Agent. Replacing a definition retires
 * its activation, even when the new tool uses the same name.
 */
export class OnDemandRegistry extends ToolEntries implements ToolRegistry {
  private readonly loaded = new WeakMap<ScopeKey, WeakSet<ToolDefinition>>()
  private readonly temporary = new WeakMap<ScopeKey, TemporarySelection>()
  private readonly catalogs = new WeakMap<ScopeKey, Catalog>()
  private readonly entry = this.createLoader([])

  private readonly initial?: ReadonlySet<string>

  /**
   * @param ctx - native root's owner. The loader inherits the same restrictions as ordinary tools.
   * @param initialTools - names initially declared among tools without a loading policy.
   */
  constructor(ctx: Context, initialTools?: readonly string[]) {
    super('an on-demand native registry')
    if (initialTools?.length) this.initial = new Set(initialTools)
    ctx.tools.register(this.entry, 'tool-registry-native:tool:load_tools')
    ctx.on('agent/inbox/claimed', ({ agent, message }) => {
      if (message.source.kind !== 'user') return
      const text = message.content.flatMap(block => block.type === 'text' ? [block.text] : []).join('\n')
      if (!text) return
      const matches = this.resolveAll(agent).filter(tool => tool.loading?.mode === 'auto' && tool.loading.matches(text))
      if (matches.length) this.update(agent, matches, true)
    })
  }

  /** Match the Agent's loader without rebuilding its catalog during inspection.
   * @param tool - registered offer.
   * @param step - captured model declarations.
   * @returns whether this loader's current projection was declared.
   */
  declaresProjection(tool: ToolDefinition, step: ToolStep): boolean {
    const loader = this.catalogs.get(step.agent)?.loader
    return tool === this.entry && loader !== undefined && step.declares(loader)
  }

  private loadable(tool: ToolDefinition): boolean {
    if (tool.loading) return tool.loading.mode !== 'eager'
    return tool !== this.entry && this.initial !== undefined && !this.initial.has(tool.name)
  }

  override get(name: string, scope?: ScopeKey): ToolDefinition | undefined {
    const tool = super.get(name, scope)
    if (scope === undefined || tool !== this.entry) return tool
    return this.catalog(scope, this.resolveAll(scope))?.loader
  }

  override getAll(scope?: ScopeKey): readonly ToolDefinition[] {
    const tools = super.getAll(scope)
    if (scope === undefined || !tools.includes(this.entry)) return tools
    const catalog = this.catalog(scope, tools)
    return tools.flatMap(tool => tool === this.entry ? catalog?.loader ?? [] : tool)
  }

  getDeclarations(scope: ScopeKey): readonly ToolDefinition[] {
    const tools = this.resolveAll(scope)
    // An allowlist may include a tool and exclude the loader. Keep that tool directly usable.
    if (!tools.includes(this.entry)) return tools
    const catalog = this.catalog(scope, tools)
    const active = this.loaded.get(scope)
    const selection = this.current(scope)
    return tools.filter(tool => tool !== this.entry && (!this.loadable(tool) || (selection?.overrides.get(tool) ?? active?.has(tool))))
      .concat(catalog ? [catalog.loader] : [])
  }

  /** Keep the loader's identity while a step is in flight, including after a successful load. */
  private catalog(scope: ScopeKey, entries: readonly ToolDefinition[]): Catalog | undefined {
    const tools = entries.filter(tool => this.loadable(tool)).sort((a, b) => a.name < b.name ? -1 : a.name > b.name ? 1 : 0)
    if (tools.length === 0) return undefined
    const previous = this.catalogs.get(scope)
    if (previous && previous.tools.length === tools.length && tools.every((tool, i) => previous.tools[i] === tool)) {
      return previous
    }
    const catalog = { tools, loader: this.createLoader(tools) }
    this.catalogs.set(scope, catalog)
    return catalog
  }

  /** Check the deadline at every read so delayed timers cannot extend a selection. */
  private current(scope: ScopeKey): TemporarySelection | undefined {
    const selection = this.temporary.get(scope)
    if (selection && Date.now() >= selection.expiresAt) {
      this.temporary.delete(scope)
      return undefined
    }
    return selection
  }

  /** Explicit loads, releases and user matches supersede temporary choices for the same definitions. */
  private update(scope: ScopeKey, tools: readonly ToolDefinition[], load: boolean): string[] {
    const active = this.loaded.get(scope) ?? new WeakSet<ToolDefinition>()
    const selection = this.current(scope)
    const changed = tools.filter(tool => (selection?.overrides.get(tool) ?? active.has(tool)) !== load)
    for (const tool of tools) {
      selection?.overrides.delete(tool)
      if (load) active.add(tool)
      else active.delete(tool)
    }
    if (selection?.overrides.size === 0) this.temporary.delete(scope)
    this.loaded.set(scope, active)
    return changed.map(tool => tool.name)
  }

  private createLoader(tools: readonly ToolDefinition[]): ToolDefinition {
    const names = tools.map(tool => tool.name)
    const list = { type: 'array', items: { type: 'string', ...names.length > 0 ? { enum: names } : {} } } as const
    const summaries = tools.map(tool => `- ${tool.name}: ${toolDiscoverySummary(tool)}`)
    const loader: ToolDefinition = defineTool({
      name: 'load_tools',
      loadingCatalog: { entries: tools, release: true },
      description: [
        'Load listed tools by name (default) or set action to "release" to remove their declarations. Changes apply to this Agent next step. Released tools can be loaded again.',
        'For one temporary change, preview then apply with tools to load, releaseTools to hide, and positive integer ttlSeconds. Use verify or rollback alone to inspect or undo it.',
        ...summaries,
      ].join('\n'),
      parameters: {
        action: { type: 'string', enum: ['load', 'release', 'preview', 'apply', 'verify', 'rollback'] },
        tools: list,
        releaseTools: list,
        ttlSeconds: { type: 'integer' },
      },
      output: {
        schema: { oneOf: [toolNames, {
          type: 'object', additionalProperties: false,
          properties: {
            action: { type: 'string', required: true },
            scope: { type: 'string', const: 'agent', required: true },
            active: { type: 'boolean', required: true },
            expiresAt: { oneOf: [{ type: 'integer' }, { type: 'null' }], required: true },
            loadedTools: { ...toolNames, required: true },
            releasedTools: { ...toolNames, required: true },
            activeTools: { ...toolNames, required: true },
          },
        }] },
        render: (args, changed) => {
          if (!Array.isArray(changed)) return [{ type: 'text', text: JSON.stringify(changed) }]
          const release = args.action === 'release'
          const verb = release ? 'Released' : 'Loaded'
          const unchanged = release ? 'Already inactive.' : 'Already loaded.'
          return [{ type: 'text', text: changed.length ? `${verb}: ${changed.join(', ')}.` : unchanged }]
        },
        presentationMeta: (args, changed) => {
          if (Array.isArray(changed)) return args.action === 'release' ? { releasedTools: changed } : { loadedTools: changed }
          return changed.action === 'preview' || changed.action === 'verify' ? { temporaryTools: changed } : changed
        },
      },
      presentCall: args => ({
        card: 'generic', kind: 'other', title: titles[args.action ?? 'load'],
        rawInput: args.ttlSeconds === undefined && !args.releaseTools ? args.tools?.join(', ') ?? '' : JSON.stringify(args),
      }),
      execute: (args, { agent }) => {
        if (!agent) throw new ToolContextUnavailableError('load_tools requires an agent')
        if (this.get('load_tools', agent) !== loader) {
          throw new ToolArgsError(['The tool list changed. Retry with the current list.'])
        }
        const { action = 'load', ttlSeconds } = args
        const select = (requested: readonly string[] = []) => {
          const unique = new Set(requested)
          const selected = tools.filter(tool => unique.has(tool.name))
          if (selected.length !== unique.size || selected.some(tool => this.get(tool.name, agent) !== tool)) {
            throw new ToolArgsError(['Select available tools from the current list.'])
          }
          return selected
        }
        if (action === 'load' || action === 'release') {
          if (!args.tools?.length || args.releaseTools || ttlSeconds !== undefined) {
            throw new ToolArgsError(['Specify only tools with at least one name for load or release.'])
          }
          return Promise.resolve(this.update(agent, select(args.tools), action === 'load'))
        }
        const base = this.loaded.get(agent)
        const current = this.current(agent)
        let selection = current
        if (action === 'preview' || action === 'apply') {
          const expiresAt = Date.now() + (ttlSeconds ?? 0) * 1000
          if (!ttlSeconds || ttlSeconds < 0 || !Number.isSafeInteger(expiresAt)) {
            throw new ToolArgsError(['Specify a positive integer ttlSeconds with a safe millisecond deadline.'])
          }
          if (current) throw new ToolArgsError(['Roll back the active selection before applying another.'])
          const overrides = new Map<ToolDefinition, boolean>()
          for (const tool of select(args.tools)) overrides.set(tool, true)
          for (const tool of select(args.releaseTools)) {
            if (overrides.has(tool)) throw new ToolArgsError(['Choose each tool for either loading or release.'])
            overrides.set(tool, false)
          }
          if (!overrides.size) throw new ToolArgsError(['Select at least one tool to load or release.'])
          selection = { expiresAt, overrides }
          if (action === 'apply') this.temporary.set(agent, selection)
        } else {
          if (args.tools || args.releaseTools || ttlSeconds !== undefined) throw new ToolArgsError(['Specify the action alone.'])
          if (action === 'rollback') {
            this.temporary.delete(agent)
            selection = undefined
          }
        }
        const loadedTools: string[] = []
        const releasedTools: string[] = []
        const activeTools: string[] = []
        for (const tool of tools) {
          const initial = base?.has(tool) ?? false
          const before = action === 'rollback' ? current?.overrides.get(tool) ?? initial : initial
          const after = selection?.overrides.get(tool) ?? initial
          if (after) activeTools.push(tool.name)
          if (before !== after) (after ? loadedTools : releasedTools).push(tool.name)
        }
        return Promise.resolve({
          action, scope: 'agent' as const, active: action !== 'preview' && selection !== undefined,
          expiresAt: selection?.expiresAt ?? null, loadedTools, releasedTools, activeTools,
        })
      },
    })
    return loader
  }
}
