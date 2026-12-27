/** Per-Agent model declarations over the native registry's scope-filtered entries. @module */
import type { Context } from '@deepseek-ai/cordis'
import type { ScopeKey } from '@deepseek-ai/dsh-scope'
import { defineTool, ToolArgsError, ToolContextUnavailableError } from '@deepseek-ai/dsh-tools'
import type { ToolDefinition, ToolRegistry } from '@deepseek-ai/dsh-tools'
import { ToolEntries } from '@deepseek-ai/dsh-tools/pipeline'

interface Catalog {
  readonly tools: readonly ToolDefinition[]
  readonly loader: ToolDefinition
}

function loadable(tool: ToolDefinition): boolean {
  return tool.loading !== undefined && tool.loading.mode !== 'eager'
}

/**
 * The host can still resolve all entries. A model step gets a stable catalog and
 * only the definitions activated for its Agent. Replacing a definition retires
 * its activation, even when the new tool uses the same name.
 */
export class OnDemandRegistry extends ToolEntries implements ToolRegistry {
  private readonly loaded = new WeakMap<ScopeKey, WeakSet<ToolDefinition>>()
  private readonly catalogs = new WeakMap<ScopeKey, Catalog>()
  private readonly entry = this.createLoader([])

  /** @param ctx - native root's owner. The loader inherits the same restrictions as ordinary tools. */
  constructor(ctx: Context) {
    super('an on-demand native registry')
    ctx.tools.register(this.entry)
    ctx.on('agent/inbox/claimed', ({ agent, message }) => {
      if (message.source.kind !== 'user') return
      const text = message.content.flatMap(block => block.type === 'text' ? [block.text] : []).join('\n')
      if (!text) return
      const matches = this.resolveAll(agent).filter(tool => tool.loading?.mode === 'auto' && tool.loading.matches(text))
      if (matches.length) this.activate(agent, matches)
    })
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
    return tools.filter(tool => tool !== this.entry && (!loadable(tool) || active?.has(tool)))
      .concat(catalog ? [catalog.loader] : [])
  }

  /** Keep the loader's identity while a step is in flight, including after a successful load. */
  private catalog(scope: ScopeKey, entries: readonly ToolDefinition[]): Catalog | undefined {
    const tools = entries.filter(loadable).sort((a, b) => a.name < b.name ? -1 : a.name > b.name ? 1 : 0)
    if (tools.length === 0) return undefined
    const previous = this.catalogs.get(scope)
    if (previous && previous.tools.length === tools.length && tools.every((tool, i) => previous.tools[i] === tool)) {
      return previous
    }
    const catalog = { tools, loader: this.createLoader(tools) }
    this.catalogs.set(scope, catalog)
    return catalog
  }

  private activate(scope: ScopeKey, tools: readonly ToolDefinition[]): string[] {
    const active = this.loaded.get(scope) ?? new WeakSet<ToolDefinition>()
    const added = tools.filter(tool => !active.has(tool))
    for (const tool of added) active.add(tool)
    this.loaded.set(scope, active)
    return added.map(tool => tool.name)
  }

  private createLoader(tools: readonly ToolDefinition[]): ToolDefinition {
    const names = tools.map(tool => tool.name)
    const summaries = tools.flatMap(({ name, loading }) =>
      loading && loading.mode !== 'eager' ? [`- ${name}: ${loading.summary}`] : [])
    return defineTool({
      name: 'load_tools',
      description: [
        'Load one or more of the following tools by name if missing from the current list. Their full parameters become available on your next step.',
        ...summaries,
      ].join('\n'),
      parameters: {
        tools: { type: 'array', required: true, items: { type: 'string', ...names.length > 0 ? { enum: names } : {} } },
      },
      output: {
        schema: { type: 'array', items: { type: 'string' } },
        render: (_args, added) => [{ type: 'text', text: added.length ? `Loaded: ${added.join(', ')}.` : 'Already loaded.' }],
        presentationMeta: (_args, added) => ({ loadedTools: added }),
      },
      presentCall: args => ({ card: 'generic', kind: 'other', title: 'Load tools', rawInput: args.tools.join(', ') }),
      execute: (args, { agent }) => {
        if (!agent) throw new ToolContextUnavailableError('load_tools requires an agent')
        if (!args.tools.length) throw new ToolArgsError(['Select at least one tool from the list.'])
        const selected = tools.filter(tool => args.tools.includes(tool.name))
        if (selected.length !== new Set(args.tools).size || selected.some(tool => this.get(tool.name, agent) !== tool)) {
          throw new ToolArgsError(['Select available tools from the current list.'])
        }
        return Promise.resolve(this.activate(agent, selected))
      },
    })
  }
}
