/** Apply one explicit operation to local context. */
import { managementState, producers, validName, validSeqs } from '../retention.ts'
import type { Session, SessionEvent, SessionSeq } from '@deepseek-ai/dsh-session'
import type { ToolRunContext } from '@deepseek-ai/dsh-tools'
import type { ResolvedToolRecallConfig } from '../config.ts'
import { changeView, results, type ContextItem } from '../context.ts'
import { RecallError } from '../errors.ts'

/** Operations exposed by context_manage. */
export const actions = ['inspect', 'restore', 'keep', 'release', 'budget', 'save', 'apply', 'delete', 'autoFold', 'stopFold'] as const

interface Request {
  action: typeof actions[number]
  seqs?: readonly number[]
  turns?: number
  maxTokens?: number
  name?: string
  source?: typeof producers[number]
}

interface ManagementResult {
  changed: SessionSeq[]
  protectedSeqs: SessionSeq[]
  unconfirmedCalls: number[]
  policies: { source: typeof producers[number]; turns: number }[]
  tokens: number
  savedMessageTokensEstimate: number
  overBudget: number
  kept: { seq: number; turns: number }[]
  selections: { name: string; seqs: number[] }[]
}

function invalid(message: string): never {
  throw new RecallError(message, 'RECALL_INVALID_ARGS')
}

function validate(args: Request, config: ResolvedToolRecallConfig) {
  const { action, seqs, name, turns, maxTokens } = args
  if (['restore', 'keep', 'release', 'save'].includes(action)) {
    if (!validSeqs(seqs) || seqs.length > config.maxSearchLimit) {
      invalid(`Use 1 to ${config.maxSearchLimit} distinct original seqs.`)
    }
  } else if (seqs !== undefined) invalid('Omit seqs for this operation.')
  if (['save', 'apply', 'delete'].includes(action)) {
    if (!validName(name) || name.length > config.snippetContextChars) invalid('Use a short, nonblank selection name without surrounding spaces.')
  } else if (name !== undefined) invalid('Omit name for this operation.')
  if (action === 'budget') {
    if (maxTokens === undefined || !Number.isSafeInteger(maxTokens) || maxTokens < 0) invalid('Use a nonnegative integer maxTokens.')
  } else if (maxTokens !== undefined) invalid('Omit maxTokens for this operation.')
  if (action === 'autoFold' || action === 'stopFold') {
    if (!args.source || !producers.includes(args.source)) invalid('Select skill-catalog or memory-baseline.')
  } else if (args.source !== undefined) invalid('Omit source for this operation.')
  if (action === 'keep' || action === 'autoFold') {
    if (turns === undefined || !Number.isSafeInteger(turns) || turns < 1) invalid('Use a positive integer turns.')
  } else if (turns !== undefined) invalid('Omit turns for this operation.')
}

/**
 * Validate a context operation against the current local view and apply any replacements atomically.
 * @param session - Calling Agent's Session.
 * @param events - Snapshot read for this operation.
 * @param exec - Current tool identity and cancellation.
 * @param args - Requested action and its operands.
 * @param config - Page and selection limits.
 * @returns Estimated cost after the operation and current protections and selections.
 */
export function manage(
  session: Session, events: readonly SessionEvent[], exec: ToolRunContext, args: Request, config: ResolvedToolRecallConfig,
): ManagementResult {
  validate(args, config)
  const { action, name = '', turns = 0, maxTokens } = args
  const { kept, selections, turn, policies, unconfirmedCalls } = managementState(session, events)
  const entries = [...results(session, events, exec.signal, config)]
  const bySeq = new Map<number, ContextItem>(entries.map(item => [item.event.seq, item]))
  const call = events.at(-1)
  if (call?.type === 'tool/call' && call.data.name === 'context_manage' && call.data.callId === exec.callId
    && session.isOwnSeq(call.seq)) {
    unconfirmedCalls.delete(call.seq)
  } else if (['keep', 'release', 'save', 'delete', 'autoFold', 'stopFold'].includes(action)) {
    invalid('Use context_manage directly in a logged model step.')
  }
  if ((action === 'apply' || action === 'delete') && !selections.has(name)) invalid('Unknown selection. Inspect available names.')
  const seqs = action === 'apply' ? selections.get(name) : args.seqs
  const selected: ContextItem[] = []
  for (const seq of seqs ?? []) {
    const item = bySeq.get(seq)
    if (!item?.manageable) invalid('Selection contains protected or unavailable context. Retry context_list.')
    selected.push(item)
  }
  if (action === 'keep' || action === 'autoFold') {
    if (!turn || !Number.isSafeInteger(turn + turns)) invalid('Use a shorter duration in an active turn.')
    for (const item of selected) kept.set(item.event.seq, turns)
  }
  if (action === 'autoFold' && args.source) policies.set(args.source, { after: events.length, expires: turn + turns })
  if (action === 'stopFold' && args.source) policies.delete(args.source)
  if (action === 'release') for (const item of selected) kept.delete(item.event.seq)
  if (action === 'save') selections.set(name, selected.map(item => item.event.seq))
  if (action === 'delete') selections.delete(name)
  const protectedSeqs = entries.filter(item => !item.manageable || kept.has(item.event.seq)).map(item => item.event.seq)
  const before = entries.reduce((sum, item) => sum + item.currentTokens, 0)
  const changes: ContextItem[] = []
  if (maxTokens !== undefined) {
    let projected = before
    for (const item of entries.reverse()) {
      if (projected <= maxTokens) break
      if (item.hidden || !item.manageable || kept.has(item.event.seq)) continue
      changes.push(item)
      projected -= item.currentTokens - item.foldedTokens
    }
  } else if (action === 'restore' || action === 'apply' || action === 'keep') {
    for (const item of selected) if (item.hidden) changes.push(item)
  }
  const saved = changeView(session, changes, action === 'budget')
  const tokens = before - saved
  return {
    changed: changes.map(item => item.event.seq), protectedSeqs,
    unconfirmedCalls: [...unconfirmedCalls],
    policies: [...policies].map(([source, policy]) => ({ source, turns: policy.expires - turn })),
    tokens, savedMessageTokensEstimate: saved, overBudget: maxTokens === undefined ? 0 : Math.max(0, tokens - maxTokens),
    kept: [...kept].filter(([seq]) => bySeq.has(seq)).map(([seq, remaining]) => ({ seq, turns: remaining })),
    selections: [...selections].map(([key, numbers]) => ({ name: key, seqs: [...numbers] })),
  }
}
