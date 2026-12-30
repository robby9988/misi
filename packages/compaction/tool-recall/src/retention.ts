/** Shared replay of successful context controls for admission and tool execution. */
import { TOOL_OUTCOME_UNKNOWN, type Session, type SessionEvent } from '@deepseek-ai/dsh-session'

/** Producers whose newly published messages can be folded after first exposure. */
export const producers = ['skill-catalog', 'memory-baseline'] as const
type Producer = typeof producers[number]

/**
 * Check a nonempty selection of original event numbers.
 * @param value - Candidate selection.
 * @returns Whether all numbers are distinct nonnegative safe integers.
 */
export function validSeqs(value: unknown): value is number[] {
  return Array.isArray(value) && value.length > 0 && new Set(value).size === value.length
    && value.every(seq => Number.isSafeInteger(seq) && seq >= 0)
}

/**
 * Reject surrounding whitespace and line breaks in selection names.
 * @param value - Candidate name.
 * @returns Whether the selection name is a single nonblank line.
 */
export function validName(value: unknown): value is string {
  return typeof value === 'string' && value.length > 0 && value.trim() === value && !/[\r\n]/u.test(value)
}

/**
 * Replay confirmed controls and track local calls whose outcomes remain unknown.
 * @param session - Current Session, excluding any inherited prefix.
 * @param events - Log including settled management results.
 * @returns Remaining retention in local turns and saved original numbers.
 */
export function managementState(session: Session, events: readonly SessionEvent[]): {
  kept: Map<number, number>
  selections: Map<string, readonly number[]>
  turn: number
  policies: Map<Producer, { after: number; expires: number }>
  unconfirmedCalls: Set<number>
} {
  const kept = new Map<number, number>()
  const unconfirmedCalls = new Set<number>()
  const selections = new Map<string, readonly number[]>()
  const policies = new Map<Producer, { after: number; expires: number }>()
  let turn = 0
  for (let index = session.inheritedEventCount; index < events.length; index++) {
    const event = events[index]
    if (event?.type === 'turn/start') turn++
    if (event?.type === 'tool/call' && event.data.name === 'context_manage') unconfirmedCalls.add(event.seq)
    if (event?.type !== 'tool/result' || event.surfaceOp !== 'append'
      || event.sourceEventSeqs?.length !== 1) continue
    const source = event.sourceEventSeqs[0]
    if (source === undefined || !unconfirmedCalls.has(source)) continue
    const call = events[source]
    if (call?.type !== 'tool/call' || call.data.name !== 'context_manage'
      || call.data.callId !== event.data.message.source.callId || call.data.turn !== event.data.turn
      || call.data.step !== event.data.step) continue
    if (event.data.error?.code === TOOL_OUTCOME_UNKNOWN) continue
    unconfirmedCalls.delete(source)
    if (event.data.message.isError) continue
    const meta = event.data.meta
    if (!meta || typeof meta !== 'object' || Array.isArray(meta)) continue
    const args = meta.contextManagement
    if (!args || typeof args !== 'object' || Array.isArray(args)) continue
    const { action, seqs, turns, name } = args
    if (args.source === 'skill-catalog' || args.source === 'memory-baseline') {
      if (action === 'stopFold') policies.delete(args.source)
      if (action === 'autoFold' && typeof turns === 'number' && turns > 0 && Number.isSafeInteger(turn + turns)) {
        policies.set(args.source, { after: event.seq, expires: turn + turns })
      }
    }
    if (action === 'delete' && validName(name)) selections.delete(name)
    if (!validSeqs(seqs) || seqs.some(seq => seq < session.inheritedEventCount || seq >= source)) continue
    if (action === 'save' && validName(name)) selections.set(name, seqs)
    if (action === 'release') for (const seq of seqs) kept.delete(seq)
    if (action === 'keep' && typeof turns === 'number' && turns > 0 && Number.isSafeInteger(turn + turns)) {
      for (const seq of seqs) kept.set(seq, turn + turns)
    }
  }
  for (const [seq, expiry] of kept) {
    if (expiry <= turn) kept.delete(seq)
    else kept.set(seq, expiry - turn)
  }
  for (const [source, policy] of policies) if (policy.expires <= turn) policies.delete(source)
  return { kept, selections, turn, policies, unconfirmedCalls }
}
