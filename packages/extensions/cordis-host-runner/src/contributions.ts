/** Project runtime registrations into a bounded directory for the calling model step. */
import type { StepTools } from '@deepseek-ai/dsh-tools'
import type { JsonValue } from '@deepseek-ai/dsh-util-values'
import { z } from 'zod'
import { InspectError, type HostCordisInspectQueryContext } from './inspect-registry.ts'

const kinds = ['tool', 'effect', 'model', 'member'] as const
const selection = z.object({
  kind: z.enum(kinds).default('tool'),
  name: z.string().trim().min(1).optional(),
  query: z.string().trim().min(1).max(256).optional(),
  offset: z.number().int().nonnegative().default(0),
})

/** Query manifest shared by the directory and its validator. */
export const contributionInput = {
  type: 'object', additionalProperties: false,
  properties: {
    kind: { type: 'string', enum: [...kinds] },
    name: { type: 'string', description: 'Exact public name or definition ID.' },
    query: { type: 'string', description: 'For member only. Search descriptions and names.' },
    offset: { type: 'integer' },
  },
}

/**
 * Report current installations without inferring invocation, approval or model execution.
 * @param context - Scoped caller and captured step.
 * @param tools - Remaining entries after the caller and registry checks.
 * @param input - One category, optional exact match and page offset.
 * @returns Live page with parallel registrations preserved.
 */
export async function contributions(
  context: HostCordisInspectQueryContext, tools: StepTools | undefined, input: unknown,
): Promise<JsonValue> {
  const { agent, toolStep, signal } = context
  if (!tools || !toolStep) throw new InspectError('Contributions require a model step', 'INSPECT_TARGET_NOT_FOUND')
  const parsed = selection.safeParse(input ?? {})
  if (!parsed.success) throw new InspectError('Provide a category, nonempty name or nonnegative offset', 'INSPECT_INVALID_INPUT')
  const { kind, name, offset, query } = parsed.data
  const { ctx } = agent
  if (kind === 'member') {
    const tool = tools.direct.find(entry => entry.name === name)
    if (!tool?.listMembers) throw new InspectError('Select a direct tool with members, such as skill', 'INSPECT_TARGET_NOT_FOUND')
    const directory = await tool.listMembers(agent, signal)
    signal.throwIfAborted()
    if (ctx.tools.get(tool.name, agent) !== tool) throw new InspectError('Tool withdrawn during discovery', 'INSPECT_TARGET_NOT_FOUND')
    const key = query?.normalize('NFKC').toLowerCase()
    const matches = key ? directory.entries.filter(entry =>
      [entry.name, entry.description].some(value => value.normalize('NFKC').toLowerCase().includes(key))) : directory.entries
    const results = matches.slice(offset, offset + 10).map(entry => ({ name: entry.name, description: entry.description }))
    const end = offset + results.length
    return { kind, complete: directory.complete, total: matches.length, results, nextOffset: end < matches.length ? end : null }
  }
  if (query) throw new InspectError('Search requires kind member', 'INSPECT_INVALID_INPUT')
  const rows: JsonValue[] = []
  if (kind === 'model') {
    const next = agent.model.current()
    if (next) {
      const adapter = ctx.get('llm')?.inspectRegistrations().find(entry => entry.routes.includes(next.provider))
      if (!name || name === next.model || name === adapter?.definitionId) {
        rows.push({
          name: next.model, provider: next.provider, status: 'selected',
          definitionId: adapter?.definitionId ?? null, instanceId: adapter?.registration.instanceId ?? null,
        })
      }
    }
  } else {
    const { toolPaths, participation } = ctx.tools.inspectContributions(agent, toolStep)
    if (kind === 'effect') {
      for (const { definitionId, surface, registration } of participation.entries) {
        if (!name || name === definitionId) rows.push({ definitionId, surface, instanceId: registration.instanceId, status: 'installed' })
      }
    } else {
      const direct = new Set(tools.direct.map(tool => tool.name))
      const catalog = new Set(tools.catalog?.entries.map(tool => tool.name))
      const paths = Map.groupBy(toolPaths.filter(path => path.visibility === 'visible'), path => path.name)
      for (const key of new Set([...direct, ...catalog])) {
        const registrations = (paths.get(key) ?? []).filter(path => !direct.has(key) || path.declared)
        if (name && key !== name && !registrations.some(path => path.definitionId === name)) continue
        rows.push({
          name: key, status: direct.has(key) ? 'direct' : 'loadable',
          ...(tools.direct.some(tool => tool.name === key && tool.listMembers) && { members: true }),
          releasable: !!tools.catalog?.release && direct.has(key) && catalog.has(key),
          registrations: registrations.map(path => ({
            definitionId: path.definitionId ?? null, instanceId: path.registration.instanceId,
            placement: path.placement, origin: path.origin,
          })),
        })
      }
    }
  }
  const results = rows.slice(offset, offset + 10)
  const end = offset + results.length
  return { kind, total: rows.length, results, nextOffset: end < rows.length ? end : null }
}
