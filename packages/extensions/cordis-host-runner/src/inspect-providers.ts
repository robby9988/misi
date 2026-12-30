/** First-party Host inspect providers that the runner registers into its inspection registry. */

import type { Context } from '@deepseek-ai/cordis'
import { getDshRuntimeVersion } from '@deepseek-ai/dsh-app-boot'
import { projectToolSchema } from '@deepseek-ai/dsh-tools'
import type { JsonValue } from '@deepseek-ai/dsh-util-values'
import type { EventApiEntry } from './api-catalog.ts'
import { queryLiveConfig } from './inspect-config.ts'
import { agentOverview } from './agent-overview.ts'
import { contributionInput, contributions } from './contributions.ts'
import { searchTools } from './tool-search.ts'
import { InspectError, type HostCordisInspectProviderRegistration, type HostCordisInspectQueryContext } from './inspect-registry.ts'

const EMPTY_INPUT = { type: 'object', properties: {}, additionalProperties: false } as const
const ANY_OUTPUT = { description: 'JSON data owned by this inspect provider.' } as const
const SERVICE_INPUT = exactInput('service', 'Exact Service key. Omit it for the compact Service and method-signature directory.')
const EVENT_INPUT = exactInput('event', 'Exact Event name. Omit it for the compact Event and listener-signature directory.')
const SERVICE_OUTPUT = {
  description: 'Compact Service directory, or one exact Service contract with only its referenced type declarations.',
} as const
const EVENT_OUTPUT = {
  description: 'Compact Event directory, or one exact Event contract with only its referenced type declarations.',
} as const
const CONFIG_INPUT: JsonValue = {
  type: 'object',
  properties: {
    entry: { type: 'string', description: 'Exact Loader entry id from the directory; returns that entry\'s projected Config schema.' },
    name: { type: 'string', description: 'Exact plugin package name; limits the directory to its entries.' },
    offset: { type: 'number', description: 'Zero-based directory offset; defaults to 0.' },
    limit: { type: 'number', description: 'Directory page size, from 1 to 100; defaults to 25.' },
  },
  additionalProperties: false,
}
const CONFIG_OUTPUT = {
  description: 'One directory page of live entries with patch ids, Config status, total, and nextOffset, or one entry\'s projected JSON Schema with shared definitions, omission acceptance, and projection limitations.',
} as const
const RUNTIME_OUTPUT = {
  description: 'Object whose version field is the exact running DSH version.',
} as const
type ApiCatalogModule = typeof import('./api-catalog.ts')

let apiCatalogPromise: Promise<{ readonly module: ApiCatalogModule; readonly hostEvents: readonly EventApiEntry[] }> | undefined

function loadApiCatalog(): Promise<{ readonly module: ApiCatalogModule; readonly hostEvents: readonly EventApiEntry[] }> {
  apiCatalogPromise ??= import('./api-catalog.ts').then(module => ({
    module,
    hostEvents: module.EVENT_API.filter(event => !event.name.startsWith('cordis/')),
  }))
  return apiCatalogPromise
}

/**
 * Construct Host providers over generated catalogs and scoped declarations. Standalone listings use the next declarations.
 * @param ctx - Host context used for live Loader Config and Agent-scoped Tool queries.
 * @returns registrations for static catalogs and live Host capabilities.
 */
export function hostInspectProviders(ctx: Context): HostCordisInspectProviderRegistration[] {
  function stepTools({ agent, toolStep }: HostCordisInspectQueryContext) {
    if (toolStep && (toolStep.agent !== agent || (toolStep.observationKey && toolStep.observationKey !== ctx.tools.observationKey))) {
      throw new InspectError('The supplied tool step belongs to another Agent or registry', 'INSPECT_INVALID_INPUT')
    }
    return toolStep?.available(name => ctx.tools.get(name, agent))
  }

  return [
    registration(
      'Service',
      'Progressive Host Service discovery: compact capability/signature directory, then one exact coding contract.',
      'listService',
      async input => (await loadApiCatalog()).module.queryServiceApi(readExact(input, 'service')) as JsonValue,
      SERVICE_INPUT,
      SERVICE_OUTPUT,
    ),
    registration(
      'Event',
      'Progressive Host Event discovery: compact listener directory, then one exact event contract.',
      'listEvents',
      async (input) => {
        const { module, hostEvents } = await loadApiCatalog()
        return module.queryEventApi(readExact(input, 'event'), hostEvents) as JsonValue
      },
      EVENT_INPUT,
      EVENT_OUTPUT,
    ),
    registration(
      'Config',
      'Progressive live plugin Config discovery: paged entry directory with schema status, then one entry\'s exact JSON Schema.',
      'listConfigs',
      input => queryLiveConfig(ctx, input),
      CONFIG_INPUT,
      CONFIG_OUTPUT,
    ),
    registration(
      'Runtime',
      'Running DSH version, the version that plugin engines.dsh ranges and DSH peer dependencies are checked against.',
      'getVersion',
      () => ({ version: getDshRuntimeVersion() }),
      undefined,
      RUNTIME_OUTPUT,
    ),
    {
      manifest: {
        id: 'Tool',
        description: 'Discover direct and loadable tools for your step. Program-only bindings are excluded.',
        methods: [{
          name: 'listTools',
          description: 'List remaining direct declarations. Set namesOnly to skip long schemas. Use load_tools for deferred tools when available. Execution checks still apply.',
          inputSchema: { type: 'object', properties: { namesOnly: { type: 'boolean' } }, additionalProperties: false },
          outputSchema: ANY_OUTPUT,
        }, {
          name: 'searchTools',
          description: 'Search by tool name or task keywords. Call direct results now. Request loadable names via load_tools for the next step. Use nextOffset for more.',
          inputSchema: {
            type: 'object', additionalProperties: false, required: ['query'],
            properties: {
              query: { type: 'string', description: 'Tool name or task keywords, up to 256 characters.' },
              offset: { type: 'integer', description: 'Nonnegative result offset, default 0.' },
            },
          },
          outputSchema: ANY_OUTPUT,
        }],
      },
      query(method, input, context) {
        if (method === 'searchTools') return Promise.resolve(searchTools(stepTools(context), input))
        if (method !== 'listTools') throw new InspectError(`unknown Tool inspect method "${method}"`, 'INSPECT_METHOD_NOT_FOUND')
        const { agent, toolStep } = context
        const entries = stepTools(context)?.direct ?? ctx.tools.getDeclarations(agent)
        const directory = { basis: toolStep ? 'step' : 'registry', names: entries.map(tool => tool.name) }
        if (input && typeof input === 'object' && !Array.isArray(input) && input.namesOnly === true) {
          return Promise.resolve(directory)
        }
        const tools = entries.map((tool) => {
          const schema = projectToolSchema(tool, true)
          return { ...schema, parameters: schema.parameters as Record<string, JsonValue> }
        })
        return Promise.resolve({ ...directory, tools })
      },
    },
    {
      manifest: {
        id: 'Agent',
        description: 'Inspect your own runtime and available choices.',
        methods: [{
          name: 'overview',
          description: 'Read preset, model routes, tool counts, delegation options, context and activity. Null means unknown. Use Tool.listTools for direct names.',
          inputSchema: EMPTY_INPUT,
          outputSchema: ANY_OUTPUT,
        }, {
          name: 'contributions',
          description: 'Inspect scoped tools (default), effects or selected model. For skill descriptions use kind member and name skill. Follow nextOffset.',
          inputSchema: contributionInput,
          outputSchema: ANY_OUTPUT,
        }],
      },
      query(method, input, context) {
        if (method === 'contributions') return contributions(context, stepTools(context), input)
        if (method !== 'overview') throw new InspectError(`unknown Agent inspect method "${method}"`, 'INSPECT_METHOD_NOT_FOUND')
        return Promise.resolve(agentOverview(context.agent, stepTools(context)))
      },
    },
  ]
}

function registration(
  id: string,
  description: string,
  method: string,
  query: (input: JsonValue | undefined) => JsonValue | Promise<JsonValue>,
  inputSchema: JsonValue = EMPTY_INPUT,
  outputSchema: JsonValue = ANY_OUTPUT,
): HostCordisInspectProviderRegistration {
  return {
    manifest: {
      id,
      description,
      methods: [{
        name: method,
        description,
        inputSchema,
        outputSchema,
      }],
    },
    async query(requested, input) {
      if (requested !== method) throw new InspectError(`unknown ${id} inspect method "${requested}"`, 'INSPECT_METHOD_NOT_FOUND')
      return await query(input)
    },
  }
}

function exactInput(field: string, description: string): JsonValue {
  return { type: 'object', properties: { [field]: { type: 'string', description } }, additionalProperties: false }
}

function readExact(input: JsonValue | undefined, field: string): string | undefined {
  if (input === undefined || input === null || Array.isArray(input) || typeof input !== 'object') return undefined
  const value = input[field]
  return typeof value === 'string' ? value : undefined
}
