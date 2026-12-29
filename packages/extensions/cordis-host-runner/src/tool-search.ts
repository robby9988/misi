/** Search the calling step's direct entries and its native loader catalog. @module */
import type { Agent } from '@deepseek-ai/dsh-agent'
import { toolDiscoverySummary, type ToolDefinition } from '@deepseek-ai/dsh-tools'
import { z } from 'zod'
import { InspectError } from './inspect-registry.ts'

const loaderSchema = z.object({
  properties: z.object({
    tools: z.object({ items: z.object({ enum: z.array(z.string()) }) }),
    action: z.object({ enum: z.array(z.string()) }).optional(),
  }),
})

function loaderProperties(direct: readonly ToolDefinition[] | undefined) {
  const loader = direct?.find(tool => tool.name === 'load_tools')
  return loader && loaderSchema.safeParse(loader.parameters).data?.properties
}

/**
 * Read only the candidates advertised by a still-live loader in the supplied step.
 * @param direct - Direct declarations after identity checks.
 * @returns Catalog names or undefined when no catalog is available.
 */
export function loaderNames(direct: readonly ToolDefinition[] | undefined): string[] | undefined {
  return loaderProperties(direct)?.tools.items.enum
}

function normalize(text: string) {
  return text.normalize('NFKC').toLowerCase().trim()
}

function words(text: string) {
  return normalize(text).match(/[\p{L}\p{N}]+/gu) ?? []
}

const querySchema = z.object({
  query: z.string().trim().min(1).max(256),
  offset: z.number().int().nonnegative().default(0),
})

const requiredNames = z.array(z.string())

function taskDetails(
  tool: ToolDefinition, candidates: ReadonlyMap<string, ToolDefinition>, direct: ReadonlyMap<string, ToolDefinition>,
) {
  const task = tool.discovery?.task
  if (!task) return undefined
  const required = requiredNames.safeParse(tool.parameters.required).data ?? []
  const sources = []
  const verifyWith = []
  for (const [name, candidate] of candidates) {
    const facts = candidate.discovery?.task?.provides
    if (!facts || tool === candidate) continue
    const status = direct.has(name) ? 'direct' : 'loadable'
    for (const [input, fact] of Object.entries(task.inputs ?? {})) {
      if (facts.includes(fact)) sources.push({ input, name, status })
    }
    if (task.verify && facts.includes(task.verify)) verifyWith.push({ name, status })
  }
  return {
    required,
    ...(task.requires ? { requires: task.requires } : {}),
    result: task.result,
    ...(sources.length ? { sources } : {}),
    ...(verifyWith.length ? { verifyWith } : {}),
  }
}

/**
 * Rank available tool names and hints locally without loading or invoking a candidate.
 * @param agent - The same viewer whose declarations supplied the catalog.
 * @param direct - Live direct entries for a single captured step.
 * @param input - Validated inspect method input.
 * @returns Up to five candidates and the next offset for this step.
 */
export function searchTools(agent: Agent, direct: readonly ToolDefinition[] | undefined, input: unknown): {
  total: number
  results: { name: string; summary: string; status: string; releasable?: boolean; task?: NonNullable<ReturnType<typeof taskDetails>> }[]
  nextOffset: number | null
} {
  if (!direct) throw new InspectError('Tool search requires a model step', 'INSPECT_TARGET_NOT_FOUND')
  const parsed = querySchema.safeParse(input)
  if (!parsed.success) throw new InspectError('Provide 1–256 characters and a nonnegative integer offset', 'INSPECT_INVALID_INPUT')
  const { query, offset } = parsed.data
  const phrase = normalize(query)
  const tokens = new Set(words(phrase).filter(word => word === phrase || !['a', 'an', 'the', 'to', 'for', 'in', 'of'].includes(word)))
  if (!tokens.size) throw new InspectError('Include a tool name or task keywords', 'INSPECT_INVALID_INPUT')
  const available = new Map(direct.map(tool => [tool.name, tool]))
  const candidates = new Map(available)
  const properties = loaderProperties(direct)
  const catalog = new Set(properties?.tools.items.enum)
  const canRelease = properties?.action?.enum.includes('release')
  for (const name of catalog) {
    if (available.has(name)) continue
    const tool = agent.ctx.tools.get(name, agent)
    if (tool) candidates.set(name, tool)
  }

  const matches = []
  for (const [name, tool] of candidates) {
    // The loader description contains every candidate name and would match every task.
    const summary = name === 'load_tools'
      ? canRelease ? 'Load or release selected tools for the next step.' : 'Load selected tools for the next step.'
      : toolDiscoverySummary(tool)
    const parts = new Set(words(name))
    const hints = new Set(words(summary))
    const discovery = tool.discovery
    const keywords = new Set([
      ...(discovery?.keywords ?? []),
      ...(discovery?.action ?? []),
      ...(discovery?.object ?? []),
      ...(discovery?.outcome ?? []),
    ].map(normalize).filter(Boolean))
    let score = 0
    for (const token of tokens) {
      if (parts.has(token)) score += 4
      else if (keywords.has(token)) score += 3
      else if (hints.has(token)) score++
    }
    for (const keyword of keywords) {
      if (/\p{Script=Han}/u.test(keyword) && phrase.includes(keyword) && !tokens.has(keyword)) score += 3
    }
    if (normalize(name) === phrase) score = Number.MAX_SAFE_INTEGER
    if (score) matches.push({ name, tool, summary, score, status: available.has(name) ? 'direct' : 'loadable' })
  }
  matches.sort((a, b) => b.score - a.score || a.name.localeCompare(b.name, 'en'))
  const results = matches.slice(offset, offset + 5).map(({ name, tool, summary, status }) => {
    const task = taskDetails(tool, candidates, available)
    return {
      name, summary, status,
      ...(canRelease && status === 'direct' && catalog.has(name) ? { releasable: true } : {}),
      ...(task ? { task } : {}),
    }
  })
  const end = offset + results.length
  return { total: matches.length, results, nextOffset: end < matches.length ? end : null }
}
