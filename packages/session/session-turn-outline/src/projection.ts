/**
 * The `turnOutline` projection unit: a pure fold of `turn/start` boundaries,
 * first human prompts, and final assistant responses into the whole-log turn
 * outline the chat rail renders for turns outside a client's paged event
 * window.
 *
 * `turn/start` — not the prompt `user/message` — anchors each entry because
 * its seq is the load-through target for a jump: the loop logs `turn/start`
 * before the turn's prompt and steps, so a window paged back through that seq
 * contains the whole turn. Previews mirror the rail's loaded-turn previews
 * (space-joined text blocks, collapsed whitespace, an ellipsis when clipped)
 * with budgets sized to the rail card's clamps — one prompt line, up to three
 * response lines — so a turn shows the same words before and after its events
 * load. The response commits at `turn/end` from a draft of the newest
 * text-bearing assistant message; draft-only applies keep the `turns` array's
 * identity, so the identity-gated change feed pushes at most three times per
 * turn (boundary, prompt, response).
 *
 * @module @deepseek-ai/dsh-session-turn-outline/projection
 */

import { z } from 'zod'
import type { ZodType } from 'zod'
import { SessionSeq, type SessionEvent } from '@deepseek-ai/dsh-session/types'
import type { ProjectionDefinition } from '@deepseek-ai/dsh-session-projection'
import type { TurnOutlineEntry, TurnOutlineState } from './types.ts'

/** Prompt budget: one rail-card line (13px over ~276px), ASCII worst case included. */
const PROMPT_PREVIEW_LIMIT = 50
/** Response budget: three rail-card lines (12px over ~276px). */
const RESPONSE_PREVIEW_LIMIT = 120

type MessageContent = SessionEvent<'user/message'>['data']['content']

/** Space-join text blocks, collapse whitespace, and cap at `limit` with a trailing ellipsis when clipped. */
function preview(content: MessageContent, limit: number): string {
  let text = ''
  let unread = false
  for (const block of content) {
    if (block.type !== 'text') continue
    if (text.length >= limit * 2) {
      unread = true
      break
    }
    // Per-block bound: the fold runs on every message event, so a single
    // multi-megabyte block must not be concatenated (and regex-normalized)
    // whole for a preview this short.
    const clipped = block.text.length > limit * 2
    const chunk = clipped ? block.text.slice(0, limit * 2) : block.text
    text += text === '' ? chunk : ` ${chunk}`
    if (clipped) {
      unread = true
      break
    }
  }
  const normalized = text.replace(/\s+/g, ' ').trim()
  if (normalized.length > limit - 1) return `${normalized.slice(0, limit - 1).trimEnd()}…`
  return unread ? `${normalized}…` : normalized
}

/**
 * Frozen `turns` arrays that already satisfy {@link strictTurnOutlineEntriesSchema}
 * by prior validation or inductive construction. Membership lets `wire.viewSchema`
 * skip O(T) re-validation on every live transition and snapshot read.
 */
const validatedTurnArrays = new WeakSet<readonly TurnOutlineEntry[]>()

function isNonNegativeSafeInt(value: number): boolean {
  return Number.isSafeInteger(value) && value >= 0 && !Object.is(value, -0)
}

const strictTurnOutlineEntriesSchema: ZodType<readonly TurnOutlineEntry[]> = z.array(z.object({
  turn: z.number().int().nonnegative(),
  seq: z.number().int().nonnegative().transform(SessionSeq),
  prompt: z.string().max(PROMPT_PREVIEW_LIMIT),
  response: z.string().max(RESPONSE_PREVIEW_LIMIT),
}).strict()).superRefine((turns, context) => {
  let previous = -1
  for (const entry of turns) {
    if (entry.turn <= previous) {
      context.addIssue({ code: 'custom', message: 'turn outline entries must be strictly increasing by turn' })
      return
    }
    previous = entry.turn
  }
}).transform((turns) => {
  for (const entry of turns) Object.freeze(entry)
  Object.freeze(turns)
  validatedTurnArrays.add(turns)
  return turns
})

const validatedTurnOutlineEntriesSchema = z.custom<readonly TurnOutlineEntry[]>(
  value => Array.isArray(value) && validatedTurnArrays.has(value),
)

const turnOutlineViewSchema: ZodType<readonly TurnOutlineEntry[]> = z.union([
  validatedTurnOutlineEntriesSchema,
  strictTurnOutlineEntriesSchema,
])

const turnOutlineStateSchema: ZodType<TurnOutlineState> = z.object({
  turns: strictTurnOutlineEntriesSchema,
  draft: z.string().max(RESPONSE_PREVIEW_LIMIT),
}).strict()

const EMPTY_TURNS: readonly TurnOutlineEntry[] = Object.freeze([])
validatedTurnArrays.add(EMPTY_TURNS)

const EMPTY_OUTLINE: TurnOutlineState = { turns: EMPTY_TURNS, draft: '' }

/** The `turnOutline` unit registered on `ctx.sessionProjections` (exported for the unit spec). */
export const turnOutlineProjectionDefinition = {
  key: 'turnOutline',
  stateVersion: 2,
  stateSchema: turnOutlineStateSchema,
  init: () => EMPTY_OUTLINE,
  apply: (state, event) => {
    // Every uninteresting event returns the same reference (Object.is gates
    // the drive), and draft-only changes keep `turns` identity (the raw-view
    // identity gate then keeps the change feed quiet).
    switch (event.type) {
      case 'turn/start': {
        const last = state.turns.at(-1)
        // Order guard: a boundary that does not advance the turn number keeps
        // the outline sorted, and a retried turn's previews land on the
        // standing entry.
        if (last !== undefined && event.data.turn <= last.turn) return state
        const turns = state.turns.slice()
        const entry: TurnOutlineEntry = Object.freeze({
          turn: event.data.turn,
          seq: event.seq,
          prompt: '',
          response: '',
        })
        turns.push(entry)
        Object.freeze(turns)
        if (validatedTurnArrays.has(state.turns)
          && isNonNegativeSafeInt(entry.turn)
          && isNonNegativeSafeInt(entry.seq)) {
          validatedTurnArrays.add(turns)
        }
        return { turns, draft: '' }
      }
      case 'user/message': {
        // Only the newest turn can still be waiting for its opening human
        // prompt; later human messages in the same turn (steering) keep the
        // first preview.
        if (event.data.source.kind !== 'user') return state
        const last = state.turns.at(-1)
        if (last === undefined || last.prompt !== '') return state
        const prompt = preview(event.data.content, PROMPT_PREVIEW_LIMIT)
        if (prompt === '') return state
        const turns = state.turns.slice()
        turns[turns.length - 1] = Object.freeze({ ...last, prompt })
        Object.freeze(turns)
        if (validatedTurnArrays.has(state.turns)) validatedTurnArrays.add(turns)
        return { turns, draft: state.draft }
      }
      case 'assistant/message': {
        // Newest text-bearing message wins; the buffer commits at turn/end.
        const draft = preview(event.data.message.content, RESPONSE_PREVIEW_LIMIT)
        if (draft === '' || draft === state.draft) return state
        return { turns: state.turns, draft }
      }
      case 'turn/end': {
        if (state.draft === '') return state
        const last = state.turns.at(-1)
        if (last === undefined || last.response === state.draft) return { turns: state.turns, draft: '' }
        const turns = state.turns.slice()
        turns[turns.length - 1] = Object.freeze({ ...last, response: state.draft })
        Object.freeze(turns)
        if (validatedTurnArrays.has(state.turns) && state.draft.length <= RESPONSE_PREVIEW_LIMIT) {
          validatedTurnArrays.add(turns)
        }
        return { turns, draft: '' }
      }
      default:
        return state
    }
  },
  applyBatch: (state, events, startIndex = 0) => {
    let turns: TurnOutlineEntry[] | undefined
    let draft = state.draft
    let changed = false
    let validated = validatedTurnArrays.has(state.turns)
    for (let index = startIndex; index < events.length; index++) {
      const event = events[index]
      /* v8 ignore next -- index stays within events.length. */
      if (event === undefined) continue
      const currentTurns = turns ?? state.turns
      switch (event.type) {
        case 'turn/start': {
          const last = currentTurns.at(-1)
          if (last !== undefined && event.data.turn <= last.turn) break
          turns ??= state.turns.slice()
          const entry: TurnOutlineEntry = Object.freeze({
            turn: event.data.turn,
            seq: event.seq,
            prompt: '',
            response: '',
          })
          if (validated && (!isNonNegativeSafeInt(entry.turn) || !isNonNegativeSafeInt(entry.seq))) {
            validated = false
          }
          turns.push(entry)
          draft = ''
          changed = true
          break
        }
        case 'user/message': {
          if (event.data.source.kind !== 'user') break
          const last = currentTurns.at(-1)
          if (last === undefined || last.prompt !== '') break
          const prompt = preview(event.data.content, PROMPT_PREVIEW_LIMIT)
          if (prompt === '') break
          turns ??= state.turns.slice()
          turns[turns.length - 1] = Object.freeze({ ...last, prompt })
          changed = true
          break
        }
        case 'assistant/message': {
          const nextDraft = preview(event.data.message.content, RESPONSE_PREVIEW_LIMIT)
          if (nextDraft === '' || nextDraft === draft) break
          draft = nextDraft
          changed = true
          break
        }
        case 'turn/end': {
          if (draft === '') break
          const last = currentTurns.at(-1)
          if (last === undefined || last.response === draft) {
            draft = ''
            changed = true
            break
          }
          if (validated && draft.length > RESPONSE_PREVIEW_LIMIT) validated = false
          turns ??= state.turns.slice()
          turns[turns.length - 1] = Object.freeze({ ...last, response: draft })
          draft = ''
          changed = true
          break
        }
        default:
          break
      }
    }
    if (!changed) return state
    if (turns === undefined) return draft === state.draft ? state : { turns: state.turns, draft }
    Object.freeze(turns)
    if (validated) validatedTurnArrays.add(turns)
    return { turns, draft }
  },
  wire: {
    viewSchema: turnOutlineViewSchema,
    view: state => state.turns,
    summary: false,
  },
} satisfies ProjectionDefinition<'turnOutline', TurnOutlineState>
