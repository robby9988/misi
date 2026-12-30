/** Inspect a single Agent attempt from its own log prefix, independently of later context changes. */

import { z } from 'zod'
import type { Message, ToolSchema } from '@deepseek-ai/dsh-llm'
import { deriveEventMessage, isReplacementSurfaceEvent, isSurfaceEvent } from '@deepseek-ai/dsh-session'
import type { SessionEvent, SessionSeq, SurfaceEvent } from '@deepseek-ai/dsh-session'
import { foldSessionSurface, type SessionLogSnapshot } from '@deepseek-ai/dsh-session-query'
import { estimateToolsTokens } from '@deepseek-ai/dsh-token-meter/estimate'
import { InsightsError } from './error.ts'
import { reportedInputTokens } from './session-facts.ts'
import type { ContextToolSchemaItem, RequestInput, RequestInputItem, RequestToolDeclaration } from './types.ts'

const catalogSchema = z.object({
  properties: z.object({ tools: z.object({ items: z.object({ enum: z.array(z.string()) }) }) }),
})
const loadResult = z.object({
  action: z.enum(['load', 'release', 'apply', 'rollback']).optional(),
  expiresAt: z.number().int().nullable().optional(),
  loadedTools: z.array(z.string()).optional(),
  releasedTools: z.array(z.string()).optional(),
})

/**
 * Price an individual declaration without array framing.
 * @param tool - active schema recorded in a request header.
 * @returns name and estimated tokens.
 */
export function sizeTool(tool: ToolSchema): ContextToolSchemaItem {
  return { name: tool.name, estimatedTokens: Math.ceil(JSON.stringify(tool).length / 4) }
}

function toolDetails(
  events: readonly SessionEvent[],
  header: SessionEvent<'request/header'>,
  toolNames: ReadonlyMap<number, string>,
): Pick<RequestInputItem, 'declarations' | 'pendingTools'> {
  const tools = header.data.header.tools ?? []
  const loader = tools.find(tool => tool.name === 'load_tools')
  const parsed = catalogSchema.safeParse(loader?.parameters)
  const catalog = new Set(parsed.data?.properties.tools.items.enum)
  const model = new Set<string>()
  let temporary: { expiresAt: number; loaded: Set<string>; hidden: Set<string> } | undefined
  // Resume starts a fresh Agent. A removal also ends the earlier activation of that name.
  if (catalog.size) {
    // A released tool may be activated automatically before the next request reuses its header.
    const cutoff = Math.max(header.seq, events.findLastIndex(event => event.type === 'step/start'))
    for (const event of events) {
      if (event.type === 'step/start' && temporary && event.time >= temporary.expiresAt) temporary = undefined
      if (event.type === 'request/header') {
        if (event.data.reason === 'resume') {
          model.clear()
          temporary = undefined
        }
        const declared = new Set(event.data.header.tools?.map(tool => tool.name))
        for (const name of model) {
          if (!declared.has(name) && !temporary?.hidden.has(name)) model.delete(name)
        }
        if (temporary) {
          for (const name of temporary.loaded) {
            if (!declared.has(name)) temporary.loaded.delete(name)
          }
        }
      } else if (event.type === 'tool/result' && !event.data.message.isError && toolNames.get(event.seq) === 'load_tools') {
        const result = loadResult.safeParse(event.data.meta).data
        if (result?.action === 'apply') {
          if (result.expiresAt != null && result.loadedTools && result.releasedTools) {
            temporary = { expiresAt: result.expiresAt, loaded: new Set(result.loadedTools), hidden: new Set(result.releasedTools) }
          }
        } else if (result?.action === 'rollback') {
          // Restored names retain their pre-selection attribution, including automatic loads.
          temporary = undefined
        } else {
          for (const name of result?.loadedTools ?? []) {
            temporary?.hidden.delete(name)
            model.add(name)
          }
          for (const name of result?.releasedTools ?? []) {
            temporary?.loaded.delete(name)
            model.delete(name)
          }
        }
      }
      if (event.seq === cutoff) break
    }
  }
  for (const name of temporary?.hidden ?? []) model.delete(name)
  for (const name of temporary?.loaded ?? []) model.add(name)
  const declarations = tools.map((tool): RequestToolDeclaration => ({
    ...sizeTool(tool),
    loading: !catalog.has(tool.name) ? 'eager' : model.has(tool.name) ? 'model' : 'auto',
  }))
  const pendingTools = [...catalog].filter(name => !tools.some(tool => tool.name === name))
  return { declarations, pendingTools }
}

function namesOf(message: Message, toolName: string | undefined): string[] {
  if (toolName !== undefined) return [toolName]
  const source = message.source
  if (source.kind === 'system-prompt' || ('form' in source && source.form === 'snapshot')) {
    return source.sections?.map(section => section.name) ?? []
  }
  return []
}

function reasonOf(event: SessionEvent, previousSeq: number | null, projected: boolean): RequestInputItem['reason'] {
  if (projected) return 'projection'
  if (previousSeq !== null && event.seq < previousSeq) return 'history'
  if (isReplacementSurfaceEvent(event)) return 'replacement'
  return 'added'
}

/**
 * Read the visible nodes and message projections from the same observation.
 * @param log - contiguous session history through the desired point.
 * @returns surface events in model order and their projected messages.
 */
export function inspectSurface(log: readonly SessionEvent[]): {
  events: SurfaceEvent[]
  projectedMessages: ReadonlyMap<SessionSeq, Message>
} {
  const { nodes, projectedMessages } = foldSessionSurface(log)
  // The fold emits only sequences present in this contiguous log.
  // oxlint-disable-next-line typescript/no-non-null-assertion
  const events = nodes.map(seq => log[seq]!).filter(isSurfaceEvent)
  return { events, projectedMessages }
}

interface RecordedAttempt {
  header: SessionEvent<'request/header'>
  settlement: SessionEvent<'assistant/attempt' | 'assistant/message'>
  attempt: number
}

function recordedAttempts(events: readonly SessionEvent[]): RecordedAttempt[] {
  const attempts: RecordedAttempt[] = []
  let header: SessionEvent<'request/header'> | undefined
  for (const event of events) {
    if (event.type === 'request/header') header = event
    if (header === undefined || (event.type !== 'assistant/message' && event.type !== 'assistant/attempt')) continue
    const previous = attempts.at(-1)
    const sameStep = previous !== undefined && previous.settlement.data.turn === event.data.turn
      && previous.settlement.data.step === event.data.step
    attempts.push({ header, settlement: event, attempt: sameStep ? previous.attempt + 1 : 1 })
  }
  return attempts
}

/**
 * Reconstruct the declared tools and visible messages before a durable assistant settlement.
 * @param log - one contiguous observation, including any inherited prefix.
 * @param requestSeq - settlement sequence, or undefined for the latest recorded attempt.
 * @param toolNames - tool names resolved at the time of each result.
 * @param estimate - the same message estimator used by the context inspector.
 * @returns metadata for this attempt only, or null before a routed request settles.
 * @throws InsightsError with INSIGHTS_INVALID_REQUEST for a sequence outside the available attempts.
 */
export function inspectRequestInput(
  log: SessionLogSnapshot,
  requestSeq: number | undefined,
  toolNames: ReadonlyMap<number, string>,
  estimate: (message: Message) => number,
): RequestInput | null {
  const { events } = log
  const attempts = recordedAttempts(events)
  const index = requestSeq === undefined ? attempts.length - 1 : attempts.findIndex(item => item.settlement.seq === requestSeq)
  const selected = attempts[index]
  if (requestSeq !== undefined && selected === undefined) {
    throw new InsightsError('Expected a recorded assistant settlement sequence', 'INSIGHTS_INVALID_REQUEST')
  }
  if (selected === undefined) return null
  const { header, settlement, attempt } = selected
  const previous = attempts[index - 1]
  const previousSeq = previous?.settlement.seq ?? null
  const nextSeq = attempts[index + 1]?.settlement.seq ?? null
  const { turn, step } = settlement.data
  const prefix = events.slice(0, settlement.seq)
  const surface = inspectSurface(prefix)
  const items: RequestInputItem[] = []
  const { config, tools } = header.data.header
  const estimatedTokens = estimateToolsTokens(header.data.header)
  const previousTokens = estimateToolsTokens(previous?.header.data.header)
  if (estimatedTokens > 0 || previousTokens > 0) {
    items.push({
      seq: header.seq, time: header.time, role: 'tools', source: 'request/header',
      form: null, blocks: [], names: tools?.map(tool => tool.name) ?? [], reason: 'declaration',
      estimatedTokens,
      ...toolDetails(prefix, header, toolNames),
      ...previous ? { toolTokenDelta: estimatedTokens - previousTokens } : {},
    })
  }
  for (const event of surface.events) {
    const { seq } = event
    const message = deriveEventMessage(event, surface.projectedMessages)
    if (message === null) continue
    const source = message.source
    items.push({
      seq, time: event.time, role: message.role, source: source.kind,
      form: 'form' in source ? source.form ?? null : null,
      blocks: [...new Set(message.content.map(block => block.type))],
      names: namesOf(message, toolNames.get(seq)),
      reason: reasonOf(event, previousSeq, surface.projectedMessages.has(seq)),
      estimatedTokens: estimate(message),
    })
  }
  return {
    seq: settlement.seq, previousSeq, nextSeq,
    turn, step, attempt,
    provider: config.provider, model: config.model,
    reportedTokens: reportedInputTokens(settlement),
    items,
  }
}
