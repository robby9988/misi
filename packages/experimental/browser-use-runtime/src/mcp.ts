/** Session-owned MCP browser processes and provider catalog activation. @module */

import type { Context } from '@deepseek-ai/cordis'
import type { Agent } from '@deepseek-ai/dsh-agent'
import Schema from '@deepseek-ai/schemastery'
import { brandString } from '@deepseek-ai/dsh-brand'
import type { BrowserUseProviderName } from '@deepseek-ai/dsh-browser-use/types'
import * as McpClient from '@deepseek-ai/dsh-mcp-client'
import type { McpConnectionStatusHandle } from '@deepseek-ai/dsh-mcp-client'
import { createScope } from '@deepseek-ai/dsh-scope'
import type { Scope } from '@deepseek-ai/dsh-scope'
import { BrowserSessionError, SessionResources } from './index.ts'
import type {} from '@deepseek-ai/dsh-browser-use'
import { defineTool, ToolContextUnavailableError, ToolRegistryUnavailableError } from '@deepseek-ai/dsh-tools'
import type { ToolDefinition } from '@deepseek-ai/dsh-tools'
import type {} from '@deepseek-ai/dsh-system-prompt'
import type {} from '@deepseek-ai/dsh-working-directory'

const MAX_TIMER_DELAY_MS = 2_147_483_647

/** Browser launch settings shared by the MCP integrations. */
export interface BrowserMcpLaunchConfig {
  /** Launch a new isolated Chromium browser for each live Session. */
  mode: 'launch'
  /** Whether Chromium runs without a visible window; defaults to true. */
  headless: boolean
  /** Chromium executable; omission uses the upstream server's installation discovery. */
  executablePath?: string
  /** Per-call timeout override in milliseconds; omission uses the MCP client default. */
  toolCallTimeoutMs?: number
  /** Milliseconds an idle Session browser stays alive before shutdown; `0` disables idle close. Omission defaults to 300000. */
  idleTimeoutMs?: number
  /** Maximum simultaneous active browser sessions across Agents. Omission defaults to 2. */
  maxConcurrentSessions?: number
}

/** Attachment to an externally owned Chromium browser. */
export interface BrowserMcpAttachConfig {
  /** Exclusively attach one live Session to the configured browser. */
  mode: 'attach'
  /** HTTP(S) debugging URL or WS(S) browser debugging endpoint. */
  endpoint: string
  /** Per-call timeout override in milliseconds; omission uses the MCP client default. */
  toolCallTimeoutMs?: number
  /**
   * Milliseconds an idle attached Session stays open before releasing the browser;
   * `0` disables idle close. Omission defaults to 300000.
   */
  idleTimeoutMs?: number
}

/** Fixed launch or attachment choice for one MCP browser provider. */
export type BrowserMcpConfig = BrowserMcpLaunchConfig | BrowserMcpAttachConfig

/** Validate the browser mode before the provider reserves browser use. */
export const BrowserMcpConfig: Schema<BrowserMcpAttachConfig | (Omit<BrowserMcpLaunchConfig, 'headless'> & { headless?: boolean }), BrowserMcpConfig> = Schema.union([
  Schema.object({
    mode: Schema.const('launch').required(),
    headless: Schema.boolean().default(true),
    executablePath: Schema.string().pattern(/\S/u),
    toolCallTimeoutMs: Schema.number().min(1),
    idleTimeoutMs: Schema.natural().max(MAX_TIMER_DELAY_MS),
    maxConcurrentSessions: Schema.natural().min(1).max(Number.MAX_SAFE_INTEGER),
  }),
  Schema.object({
    mode: Schema.const('attach').required(),
    endpoint: Schema.string().pattern(/^https?:\/\/[^\s/]+|^wss?:\/\/[^\s/]+/u).required(),
    toolCallTimeoutMs: Schema.number().min(1),
    idleTimeoutMs: Schema.natural().max(MAX_TIMER_DELAY_MS),
  }),
])

/**
 * Reject an invalid debugging endpoint before acquiring provider or browser resources.
 * @param config - schema-validated browser selection.
 */
export function validateBrowserMcpConfig(config: BrowserMcpConfig): void {
  if (config.mode !== 'attach') return
  let endpoint: URL
  try {
    endpoint = new URL(config.endpoint)
  } catch (error) {
    throw new Error('browser endpoint must be a valid HTTP(S) or WS(S) URL', { cause: error })
  }
  if (!['http:', 'https:', 'ws:', 'wss:'].includes(endpoint.protocol) || /\s/u.test(config.endpoint)) {
    throw new Error('browser endpoint must be a valid HTTP(S) or WS(S) URL without whitespace')
  }
}

/** Provider-owned connection options for one live Session. */
export interface SessionMcpOptions {
  /** Provider identity and MCP tool namespace. */
  name: string
  /** Whether another live Session must wait for the attached browser to be released. */
  exclusive: boolean
  /** Executable used to start the installed MCP server. */
  command: string
  /** Arguments passed directly without a shell. */
  args: string[]
  /** Explicit overrides merged into the MCP client's scrubbed child environment. */
  env?: Record<string, string>
  /** Per-call timeout override; omission retains the MCP client default. */
  toolCallTimeoutMs?: number
  /** Milliseconds an idle Session browser stays alive before shutdown; `0` disables idle close. Defaults to `300000`. */
  idleTimeoutMs?: number
  /** Maximum simultaneous active browser sessions when `exclusive` is false. Defaults to `2`. */
  maxConcurrentSessions?: number
}

interface ClientState {
  /** Scope owning this Agent's lightweight lazy connect tool. */
  readonly connectScope: Scope
  /** Exact connect tool registered for this Agent. */
  readonly connectTool: ToolDefinition
  /** True while this Agent's own MCP client is mounting so `refreshBlockedMasks` does not deny its own tools. */
  opening?: boolean
  /** Deny-mask hiding inherited browser tools from ancestor Agents until this Agent connects its own browser. */
  mask?: Scope
  /** The Agent's own active MCP client; absent until connected or after idle close. */
  client?: McpConnectionStatusHandle
}

/** One Agent's browser scope and the MCP client mounted in it. */
interface SessionClient {
  readonly scope: Scope
  readonly client: McpConnectionStatusHandle
}

/**
 * List the entries an Agent's root offers; without a selected root it offers none.
 * Under a PTC root these exclude the browser tools, which programs bind instead.
 * @param ctx - context reading the tool registry.
 * @param agent - viewing Agent.
 * @returns the root's entries for the Agent.
 */
function rootEntries(ctx: Context, agent: Agent): readonly ToolDefinition[] {
  try {
    return ctx.tools.getAll(agent)
  } catch (error: unknown) {
    if (error instanceof ToolRegistryUnavailableError) return []
    throw error
  }
}

/**
 * Register a lightweight per-Agent connect control during Agent creation and spawn
 * each Session's MCP browser process lazily on first use. Idle browser processes shut
 * down after `idleTimeoutMs`, concurrency is bounded by `maxConcurrentSessions` (or `1`
 * when `exclusive`), calls are serialized per Session, and unload closes every server
 * before releasing registration.
 * @param ctx - provider context supplying browser use, Agents, tools, prompt assembly, and working directories.
 * @param options - provider identity, attachment exclusivity, executable, idle timeout, and concurrency configuration.
 * @throws when the working-directory provider is absent or resource limits are invalid, before browser resources are registered.
 */
export function mountSessionMcp(ctx: Context, options: SessionMcpOptions): void {
  const workingDirectory = ctx.get('workingDirectory')
  if (workingDirectory === undefined) throw new Error(`${options.name}: browser MCP requires a working-directory provider`)
  let resources!: SessionResources<SessionClient>
  const clients = new Map<Agent, ClientState>()
  const toolPrefix = `mcp__${options.name}__`
  const connectName = `${toolPrefix}connect`
  const resourceTools = new Set(['list_mcp_resources', 'list_mcp_resource_templates', 'read_mcp_resource'])
  let stopping = false
  let refreshingMasks = false

  const refreshBlockedMasks = (): void => {
    if (stopping || refreshingMasks) return
    refreshingMasks = true
    try {
      for (const [agent, state] of clients) {
        if (state.client !== undefined || state.opening === true) continue
        const inherited = rootEntries(ctx, agent)
          .filter(tool => tool.name.startsWith(toolPrefix) && tool !== state.connectTool)
        if (inherited.length === 0) continue
        state.mask ??= createScope(ctx, agent)
        state.mask.ctx.tools.restrict({ deny: inherited.map(tool => tool.name) })
      }
    } finally {
      refreshingMasks = false
    }
  }

  ctx.effect(function* () {
    yield ctx.browserUse.register(brandString<BrowserUseProviderName>(options.name))
    resources = new SessionResources(ctx, {
      label: options.name,
      exclusive: options.exclusive,
      ...options.idleTimeoutMs === undefined ? {} : { idleTimeoutMs: options.idleTimeoutMs },
      ...options.maxConcurrentSessions === undefined ? {} : { maxConcurrentSessions: options.maxConcurrentSessions },
      async open(agent, signal) {
        const scope = createScope(ctx, agent)
        let cancellation: Promise<void> | undefined
        const cancel = (): void => { cancellation = scope.dispose() }
        signal.addEventListener('abort', cancel, { once: true })
        try {
          signal.throwIfAborted()
          // A descendant Agent runs only the browser tools its own client registered, never this Session's browser.
          scope.ctx.on('tools/execute', async (exec, next) => {
            if (!exec.name.startsWith(toolPrefix) || exec.name === connectName || exec.agent === agent) return next()
            // A call that resolved no definition runs no browser tool; dispatch fails it as an unknown tool.
            if (exec.definition === undefined) return next()
            const caller = exec.agent
            /* v8 ignore next -- a scope-tagged listener receives only calls that name an Agent */
            const own = caller === undefined ? undefined : clients.get(caller)?.client
            if (own?.registers(exec.definition) === true) return next()
            throw new BrowserSessionError(`${options.name}: browser tool belongs to another Session`, 'BROWSER_FOREIGN_SESSION')
          })
          // A host per Agent mounts the client in the Agent's scope and reports the tools that client registered.
          const state = clients.get(agent)
          if (state !== undefined) state.opening = true
          const host = new McpClient.McpClientHost(scope.ctx.isolate('mcpClientHost'))
          let client: McpConnectionStatusHandle
          try {
            client = await host.mount(McpClient.Config({
              transport: 'stdio',
              serverName: options.name,
              command: options.command,
              args: options.args,
              ...options.env === undefined ? {} : { env: options.env },
              cwd: await workingDirectory.ensure(agent, signal),
              ...options.toolCallTimeoutMs === undefined ? {} : { toolCallTimeoutMs: options.toolCallTimeoutMs },
              failOnStartupError: true,
              reconnect: { enabled: false },
            })).ready
          } finally {
            if (state !== undefined) delete state.opening
          }
          signal.throwIfAborted()
          if (state !== undefined) {
            state.client = client
            if (state.mask !== undefined) {
              const mask = state.mask
              delete state.mask
              await mask.dispose()
            }
          }
          return {
            value: { scope, client },
            close() {
              const active = clients.get(agent)
              if (active?.client === client) {
                delete active.client
                refreshBlockedMasks()
              }
              return scope.dispose()
            },
          }
        } catch (error) {
          await (cancellation ?? scope.dispose())
          throw error
        } finally {
          signal.removeEventListener('abort', cancel)
        }
      },
    })
    yield async () => {
      stopping = true
      await resources.dispose()
      const states = [...clients.values()]
      clients.clear()
      await Promise.allSettled(states.flatMap(state => [
        ...(state.mask === undefined ? [] : [state.mask.dispose()]),
        state.connectScope.dispose(),
      ]))
    }
  }, `${options.name}.sessions`)
  ctx.on('agent/created', ({ agent }) => {
    if (stopping) return
    const connectScope = createScope(ctx, agent)
    const connectTool = defineTool({
      name: connectName,
      description: `Connect to the ${options.name} browser MCP server on first use. After connecting, its browser tools become available in the next tool step.`,
      parameters: {},
      output: {
        schema: { type: 'string' },
        render: (_args, value) => [{ type: 'text', text: value }],
      },
      execute: async (_args, exec) => {
        if (exec.agent === undefined) {
          throw new ToolContextUnavailableError(`${options.name}: browser tools require a calling Agent`)
        }
        if (exec.agent !== agent) {
          throw new BrowserSessionError(`${options.name}: browser tool belongs to another Session`, 'BROWSER_FOREIGN_SESSION')
        }
        const session = await resources.get(agent, exec.signal)
        const current = session.client.current()
        const count = current.state === 'connected' ? current.toolCount : 0
        return `Connected to browser MCP server ${options.name}; ${count} tools are available.`
      },
    })
    connectScope.ctx.on('tools/execute', async (exec, next) => {
      if (exec.name !== connectName || exec.agent === agent) return next()
      if (exec.definition === connectTool) {
        throw new BrowserSessionError(`${options.name}: browser tool belongs to another Session`, 'BROWSER_FOREIGN_SESSION')
      }
      return next()
    })
    connectScope.ctx.tools.register(connectTool)
    const state: ClientState = { connectScope, connectTool }
    agent.ctx.effect(() => async () => {
      clients.delete(agent)
      await state.mask?.dispose()
      await connectScope.dispose()
    }, `${options.name}.activation`)
    clients.set(agent, state)
    refreshBlockedMasks()
  }, { prepend: true })
  ctx.on('tools/change', refreshBlockedMasks)
  ctx.on('tools/execute', async (exec, next) => {
    if (exec.name === connectName) {
      if (exec.agent === undefined) throw new ToolContextUnavailableError(`${options.name}: browser tools require a calling Agent`)
      return next()
    }
    const ownResource = resourceTools.has(exec.name)
      && typeof exec.arguments === 'object' && exec.arguments !== null
      && (exec.arguments as { server?: unknown }).server === options.name
    if (!exec.name.startsWith(toolPrefix) && !ownResource) return next()
    const agent = exec.agent
    if (agent === undefined) throw new ToolContextUnavailableError(`${options.name}: browser tools require a calling Agent`)
    if (clients.get(agent)?.client === undefined) {
      throw new BrowserSessionError(`${options.name}: browser tool belongs to another Session`, 'BROWSER_FOREIGN_SESSION')
    }
    return resources.run(agent, exec.signal, async (_scope, combined) => {
      const original = exec.signal
      exec.signal = combined
      try {
        return await next()
      } finally {
        exec.signal = original
      }
    })
  })
  ctx.on('system-prompt/assemble', async (_assembly, { agent }, next) => {
    const assembly = await next()
    if (agent === undefined || clients.get(agent)?.client !== undefined) return assembly
    return { ...assembly, sections: assembly.sections.filter(section => section.name !== `mcp:${options.name}`) }
  })
}
