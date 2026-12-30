/** Fixed-size recovery facts; positional attachment prices remain a rebuildable cache. */
import { z } from 'zod'
import { assembleAssistantStream } from '@deepseek-ai/dsh-llm'
import type { AssistantStreamRecord, ContentBlock, TokenUsage } from '@deepseek-ai/dsh-llm'
import { canonicalHeader, deriveEventMessage, SessionSeq } from '@deepseek-ai/dsh-session'
import type { SessionEvent } from '@deepseek-ai/dsh-session'
import type { ProjectionDefinition } from '@deepseek-ai/dsh-session-projection'
import { estimateContent, estimateMessage, estimateStructuralBlock, ROLE_OVERHEAD } from './estimate.ts'

const CHARS_PER_TOKEN = 4
const BLOCK_OVERHEAD = 4

interface StreamBlockMetric {
  readonly blockType: string
  textLength: number
  toolCallNameLength: number
  toolCallArgumentsLength: number
  closedBlock: ContentBlock | undefined
}

function estimateFallbackStream(stream: readonly AssistantStreamRecord[]): number {
  const content = assembleAssistantStream(stream).blocks()
  /* v8 ignore next -- reached only for unknown stream variants where assembleAssistantStream throws. */
  return content.length === 0 ? 0 : estimateContent(content) + ROLE_OVERHEAD
}

/**
 * Price one compact provider stream directly from record lengths and closed
 * blocks without concatenating delta strings or allocating a BlockAssembler.
 * Matches `assembleAssistantStream(stream).blocks()` + `estimateContent` +
 * `ROLE_OVERHEAD` across closed/open blocks, stragglers, and max-tokens
 * tool-call pruning, delegating unknown variants to preserve exact error types.
 */
function estimateAssistantStreamTokens(stream: readonly AssistantStreamRecord[]): number {
  if (stream.length === 0) return 0
  const partials = new Map<number, StreamBlockMetric>()
  let finishKind: string | undefined
  const ensure = (index: number, blockType: string): StreamBlockMetric => {
    let partial = partials.get(index)
    if (partial === undefined) {
      partial = {
        blockType,
        textLength: 0,
        toolCallNameLength: 0,
        toolCallArgumentsLength: 0,
        closedBlock: undefined,
      }
      partials.set(index, partial)
    }
    return partial
  }
  for (const record of stream) {
    switch (record.type) {
      case 'text-chunks': {
        const partial = ensure(record.index, 'text')
        if (partial.closedBlock !== undefined) break
        for (const fragment of record.texts) partial.textLength += fragment.length
        break
      }
      case 'reasoning-chunks': {
        const partial = ensure(record.index, 'reasoning')
        if (partial.closedBlock !== undefined) break
        for (const fragment of record.texts) partial.textLength += fragment.length
        break
      }
      case 'tool-call-chunks': {
        const partial = ensure(record.index, 'tool-call')
        if (partial.closedBlock !== undefined) break
        if (record.name) partial.toolCallNameLength = record.name.length
        for (const fragment of record.args) partial.toolCallArgumentsLength += fragment.length
        break
      }
      case 'chunk': {
        const chunk = record.chunk
        switch (chunk.type) {
          case 'block-start':
            ensure(chunk.index, chunk.blockType)
            break
          case 'text-delta': {
            const partial = ensure(chunk.index, 'text')
            if (partial.closedBlock === undefined) partial.textLength += chunk.text.length
            break
          }
          case 'reasoning-delta': {
            const partial = ensure(chunk.index, 'reasoning')
            if (partial.closedBlock === undefined) partial.textLength += chunk.text.length
            break
          }
          case 'tool-call-delta': {
            const partial = ensure(chunk.index, 'tool-call')
            if (partial.closedBlock !== undefined) break
            if (chunk.name) partial.toolCallNameLength = chunk.name.length
            partial.toolCallArgumentsLength += chunk.argumentsDelta.length
            break
          }
          case 'block-end': {
            const partial = ensure(chunk.index, chunk.block.type)
            if (partial.closedBlock === undefined) partial.closedBlock = chunk.block
            break
          }
          case 'usage':
            break
          case 'finish':
            finishKind = chunk.reason.kind
            break
          default:
            return estimateFallbackStream(stream)
        }
        break
      }
      default:
        return estimateFallbackStream(stream)
    }
  }
  const dropToolCalls = finishKind === 'max-tokens'
  let kept = 0
  let tokens = 0
  for (const partial of partials.values()) {
    const closed = partial.closedBlock
    if (closed !== undefined) {
      if (dropToolCalls && closed.type === 'tool-call') continue
      kept += 1
      switch (closed.type) {
        case 'text':
        case 'reasoning':
          tokens += Math.ceil(closed.text.length / CHARS_PER_TOKEN) + BLOCK_OVERHEAD
          break
        case 'tool-call':
          tokens += Math.ceil(closed.name.length / CHARS_PER_TOKEN)
            + Math.ceil(closed.arguments.length / CHARS_PER_TOKEN)
            + BLOCK_OVERHEAD
          break
        default:
          tokens += estimateStructuralBlock(closed)
      }
      continue
    }
    switch (partial.blockType) {
      case 'text':
      case 'reasoning':
        kept += 1
        tokens += Math.ceil(partial.textLength / CHARS_PER_TOKEN) + BLOCK_OVERHEAD
        break
      case 'tool-call':
        if (dropToolCalls) continue
        kept += 1
        tokens += Math.ceil(partial.toolCallNameLength / CHARS_PER_TOKEN)
          + Math.ceil(partial.toolCallArgumentsLength / CHARS_PER_TOKEN)
          + BLOCK_OVERHEAD
        break
      default:
        return estimateFallbackStream(stream)
    }
  }
  return kept === 0 ? 0 : tokens + ROLE_OVERHEAD
}

const seqSchema = z.number().int().nonnegative().max(Number.MAX_SAFE_INTEGER).transform(SessionSeq)
const countSchema = z.number()
const usageFields = z.looseObject({
  inputTokens: countSchema,
  outputTokens: countSchema,
  totalTokens: countSchema.optional(),
  cacheReadTokens: countSchema.optional(),
  cacheWriteTokens: countSchema.optional(),
  reasoningTokens: countSchema.optional(),
})
// Keep provider fields and optional-property presence exactly as recorded.
const usageSchema = z.custom<TokenUsage>(value => usageFields.safeParse(value).success)

const measurementStateSchema = z.object({
  headerSeq: seqSchema.nullable(),
  stepStart: z.object({ turn: z.number(), step: z.number() }).strict().nullable(),
  anchor: z.object({
    headerSeq: seqSchema.nullable(),
    assistantTokens: countSchema,
    usage: usageSchema.nullable(),
  }).strict().nullable(),
  invalidSeq: seqSchema.nullable(),
}).strict()

/** One header reference, one open step, and the latest successful call's usage facts. */
export type MeasurementState = z.infer<typeof measurementStateSchema>

/**
 * Advance one measurement prefix without mutating its previous state.
 * @param state - measurement facts before the candidate event.
 * @param event - next committed journal event.
 * @returns updated measurement facts.
 * @throws the original measurement error for invalid boundaries or payloads.
 */
export function advanceMeasurement(state: MeasurementState, event: SessionEvent): MeasurementState {
  switch (event.type) {
    case 'request/header':
      canonicalHeader(event.data.header)
      return { ...state, headerSeq: event.seq }
    case 'step/start':
      if (state.stepStart !== null) {
        throw new Error(`token meter: step/start at seq ${event.seq} arrived before turn ${state.stepStart.turn}/step ${state.stepStart.step} ended`)
      }
      return { ...state, stepStart: { turn: event.data.turn, step: event.data.step } }
    case 'step/end':
      if (state.stepStart === null
        || state.stepStart.turn !== event.data.turn
        || state.stepStart.step !== event.data.step) {
        throw new Error(`token meter: step/end at seq ${event.seq} has no matching step/start event`)
      }
      return { ...state, stepStart: null }
    case 'assistant/message': {
      if (state.stepStart === null
        || state.stepStart.turn !== event.data.turn
        || state.stepStart.step !== event.data.step) {
        throw new Error(`token meter: assistant/message at seq ${event.seq} has no matching step/start event`)
      }
      let assistantTokens: number
      let usage: TokenUsage | null = null
      if (event.data.usage !== undefined && state.headerSeq !== null) {
        assistantTokens = estimateAssistantStreamTokens(event.data.stream)
        usage = event.data.usage
      } else {
        const message = deriveEventMessage(event)
        assistantTokens = message === null ? 0 : estimateMessage(message)
      }
      return { ...state, anchor: { headerSeq: state.headerSeq, assistantTokens, usage } }
    }
    default:
      return state
  }
}

/** Host-only measurement facts, independent of session and surface length. */
export const measurementProjectionDefinition = {
  key: 'tokenMeasurement',
  stateVersion: 2,
  stateSchema: measurementStateSchema,
  init: (): MeasurementState => ({ headerSeq: null, stepStart: null, anchor: null, invalidSeq: null }),
  apply: (state, event) => {
    if (state.invalidSeq !== null) return state
    try {
      return advanceMeasurement(state, event)
    } catch (_error) {
      // Retain the first failed position. measure() repeats the calculation there
      // to report its original error without blocking unrelated projection units.
      return { ...state, invalidSeq: event.seq }
    }
  },
} satisfies ProjectionDefinition<'tokenMeasurement', MeasurementState>
