/** Read-only evidence from committed assistant tool blocks through the next recorded input. */
import { z } from 'zod'
import type { SessionEvent } from '@deepseek-ai/dsh-session'
import { foldSessionSurface } from '@deepseek-ai/dsh-session-query'
import { diffsFromMeta } from '../packages/fs/tool-fs/src/diff.ts'
import { requestKey } from './task-bindings.ts'

type Result = SessionEvent<'tool/result'>
type Attempt = { seq: number; turn: number; step: number; header: number | undefined; names: Set<string> | undefined }

type Feedback = {
  request: number
  turn: number
  step: number
  block: number
  name: string
  callId: string
  header: number | undefined
} & ({
  gap: 'ambiguous' | 'conflicting-call' | 'missing-result' | 'conflicting-result'
  call?: number | null
} | {
  call: number | null
  result: number
  error: boolean
  code: string | undefined
  reported: ReturnType<typeof reportedChange>
  next: Omit<Attempt, 'names'> | null
  feedback: 'no-next-request' | 'replaced' | 'in-history'
  replacements: number[]
})

const names = z.array(z.string().min(1))
const temporarySelection = z.object({
  scope: z.literal('agent'),
  active: z.boolean(),
  expiresAt: z.number().int().nullable(),
  activeTools: names,
  loadedTools: names,
  releasedTools: names,
})
const loaderChange = z.union([
  z.strictObject({ loadedTools: names }),
  z.strictObject({ releasedTools: names }),
  temporarySelection.extend({ action: z.enum(['apply', 'rollback']) }),
  z.strictObject({ temporaryTools: temporarySelection.extend({ action: z.enum(['preview', 'verify']) }) }),
])

function reportedChange(name: string, result: Result, before: Attempt, after?: Attempt) {
  if (result.data.message.isError) return
  if (name === 'edit') {
    const diffs = diffsFromMeta(result.data.meta)
    if (diffs) return { kind: 'edit' as const, reportedHunks: diffs.length }
  }
  if (name !== 'load_tools') return
  const change = loaderChange.safeParse(result.data.meta).data
  if (!change) return
  const declaration = (tool: string) => ({
    name: tool, before: before.names?.has(tool) ?? null, after: after?.names?.has(tool) ?? null,
  })
  if ('temporaryTools' in change) return { kind: 'load_tools' as const, action: change.temporaryTools.action, tools: [] }
  if ('action' in change) {
    return {
      kind: 'load_tools' as const,
      action: change.action,
      tools: [
        ...change.loadedTools.map(tool => ({ ...declaration(tool), change: 'load' })),
        ...change.releasedTools.map(tool => ({ ...declaration(tool), change: 'release' })),
      ],
    }
  }
  const changed = 'loadedTools' in change ? change.loadedTools : change.releasedTools
  return {
    kind: 'load_tools' as const,
    action: 'loadedTools' in change ? 'load' : 'release',
    tools: changed.map(declaration),
  }
}

/**
 * Follow direct requests in one complete log. A call record alone cannot establish execution.
 * @param events - Full ordered log, including inherited history used by the surface fold.
 * @param inherited - Prefix excluded from this Agent's own requests.
 * @returns One row per local assistant tool block, without arguments or result bodies.
 */
export function taskFeedback(events: readonly SessionEvent[], inherited: number): Feedback[] {
  const own = events.slice(inherited)
  const calls = Map.groupBy(own.filter(e => e.type === 'tool/call'),
    e => requestKey(e.data.turn, e.data.step, e.data.callId))
  const results = Map.groupBy(own.filter(e => e.type === 'tool/result').filter(e => e.surfaceOp === 'append'),
    e => requestKey(e.data.turn, e.data.step, e.data.message.toolCallId))
  const replaced = new Map<number, number>()
  for (const change of foldSessionSurface(events).replacements) {
    for (const seq of change.shadowedSeqs) replaced.set(seq, change.seq)
  }

  const attempts: Attempt[] = []
  const requests = []
  let header: number | undefined
  let declared: Set<string> | undefined
  for (const event of own) {
    if (event.type === 'request/header') {
      header = event.seq
      // Projected fixtures may omit the entire declaration list.
      declared = event.data.header.tools && new Set(event.data.header.tools.map(tool => tool.name))
    }
    if (event.type !== 'assistant/attempt' && !(event.type === 'assistant/message' && event.surfaceOp === 'append')) continue
    const { turn, step } = event.data
    const attempt = { seq: event.seq, turn, step, header, names: declared }
    attempts.push(attempt)
    if (event.type !== 'assistant/message') continue
    for (const [index, block] of event.data.message.content.entries()) {
      if (block.type !== 'tool-call') continue
      requests.push({ key: requestKey(turn, step, block.id), block, index, attempt, nextIndex: attempts.length })
    }
  }
  const grouped = Map.groupBy(requests, request => request.key)
  return requests.map<Feedback>(({ key, block, index, attempt, nextIndex }) => {
    const starts = calls.get(key) ?? []
    const ends = results.get(key) ?? []
    const call = starts[0]
    const result = ends[0]
    const base = {
      request: attempt.seq, turn: attempt.turn, step: attempt.step, block: index,
      name: block.name, callId: block.id, header: attempt.header,
    }
    if (grouped.get(key)?.length !== 1 || starts.length > 1 || ends.length > 1) {
      return { ...base, gap: 'ambiguous' }
    }
    const next = attempts[nextIndex]
    if (call && (call.data.name !== block.name || call.seq <= attempt.seq || (next && call.seq >= next.seq))) {
      return { ...base, gap: 'conflicting-call' }
    }
    const start = { ...base, call: call?.seq ?? null }
    if (!result) return { ...start, gap: 'missing-result' }
    if (result.seq <= (call?.seq ?? attempt.seq) || (next && result.seq >= next.seq)
      || (result.sourceEventSeqs && (!call || !result.sourceEventSeqs.includes(call.seq)))) {
      return { ...start, gap: 'conflicting-result' }
    }

    // A replacement may itself be shadowed by a subsequent summary before the next request.
    const replacements: number[] = []
    let shadow = replaced.get(result.seq)
    while (shadow !== undefined) {
      replacements.push(shadow)
      shadow = replaced.get(shadow)
    }
    return {
      ...start, result: result.seq, error: result.data.message.isError === true, code: result.data.error?.code,
      reported: call && reportedChange(block.name, result, attempt, next),
      next: next ? { seq: next.seq, turn: next.turn, step: next.step, header: next.header } : null,
      feedback: !next ? 'no-next-request' : replacements.some(seq => seq < next.seq) ? 'replaced' : 'in-history',
      replacements,
    }
  })
}

/**
 * Render evidence in log order without including file content or tool arguments.
 * @param row - One observed assistant request.
 * @returns A single diagnostic line with event sequence numbers.
 */
export function feedbackLine(row: Feedback): string {
  const request = `#${row.request}[${row.block}] ${JSON.stringify(row.name)}`
  if ('gap' in row) return `${request} · ${row.gap}`
  const outcome = row.error ? row.code ?? 'error' : 'ok'
  const call = row.call === null ? 'unknown' : `#${row.call}`
  const result = `call record ${call} → result #${row.result} ${outcome}`
  const changes = row.reported ? ` · reported ${JSON.stringify(row.reported)}` : ''
  const history = row.replacements.length ? ` · replaced by ${row.replacements.map(seq => `#${seq}`).join(' → ')}` : ''
  const next = row.next ? ` → input @#${row.next.seq}` : ''
  return `${request} → ${result}${changes}${next} · ${row.feedback}${history}`
}
