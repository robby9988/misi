/** Process-local assistant state retained for reconnecting Web followers. */

import type { AssistantStreamFrame } from '@deepseek-ai/dsh-agent'
import type { StreamChunk, ToolCallId } from '@deepseek-ai/dsh-llm'
import type { SessionSeqCursor } from '@deepseek-ai/dsh-session'
import { assertNever, deepFreeze, snapshotJsonValue, type JsonValue } from '@deepseek-ai/dsh-util-values'
import type {
  SessionAssistantStreamAttempt,
  SessionAssistantStreamBaseline,
} from './types.ts'

type CompactRecord =
  | {
    type: 'text-chunks' | 'reasoning-chunks'
    time0: number
    index: number
    dt: number[]
    texts: string[]
    lastTime: number
  }
  | {
    type: 'tool-call-chunks'
    time0: number
    index: number
    dt: number[]
    id: ToolCallId
    name?: string
    args: string[]
    lastTime: number
  }
  | { type: 'chunk'; time: number; chunk: StreamChunk }

interface MutableAttempt {
  readonly attemptId: SessionAssistantStreamAttempt['attemptId']
  readonly startedAfterSeq: SessionSeqCursor
  readonly turn: number
  readonly step: number
  readonly records: CompactRecord[]
  nextIndex: number
}

const EMPTY_BASELINE: SessionAssistantStreamBaseline = { revision: 0 }

function safeTimeGap(previous: number, next: number): number | undefined {
  const gap = next - previous
  return Number.isSafeInteger(gap) && previous + gap === next ? gap : undefined
}

/** Retain an immutable raw chunk directly when already frozen, otherwise detach once. */
function freezeRawChunk(chunk: StreamChunk): StreamChunk {
  if (Object.isFrozen(chunk)) return chunk
  const snapshot = snapshotJsonValue(chunk)
  /* v8 ignore next -- trusted Agent stream frames carry lossless JSON chunks. */
  if (snapshot === undefined) throw new TypeError('Assistant stream chunk must be losslessly JSON-serializable')
  return deepFreeze(snapshot)
}

/**
 * Append one already-validated Agent chunk into compact runs without re-cloning
 * or re-freezing per-token delta objects.
 */
function appendCompactChunk(records: CompactRecord[], time: number, chunk: StreamChunk): void {
  const previous = records.at(-1)
  switch (chunk.type) {
    case 'text-delta':
    case 'reasoning-delta': {
      const runType = chunk.type === 'text-delta' ? 'text-chunks' : 'reasoning-chunks'
      const gap = previous !== undefined && previous.type === runType ? safeTimeGap(previous.lastTime, time) : undefined
      if (previous !== undefined && previous.type === runType && previous.index === chunk.index && gap !== undefined) {
        previous.dt.push(gap)
        previous.texts.push(chunk.text)
        previous.lastTime = time
      } else {
        records.push({ type: runType, time0: time, index: chunk.index, dt: [], texts: [chunk.text], lastTime: time })
      }
      return
    }
    case 'tool-call-delta': {
      if (chunk.id.length === 0 || chunk.name === '') {
        records.push({ type: 'chunk', time, chunk: freezeRawChunk(chunk) })
        return
      }
      const gap = previous?.type === 'tool-call-chunks' ? safeTimeGap(previous.lastTime, time) : undefined
      const sameName = previous?.type === 'tool-call-chunks'
        && Object.hasOwn(previous, 'name') === Object.hasOwn(chunk, 'name')
        && previous.name === chunk.name
      if (previous?.type === 'tool-call-chunks'
        && previous.index === chunk.index
        && previous.id === chunk.id
        && sameName
        && gap !== undefined) {
        previous.dt.push(gap)
        previous.args.push(chunk.argumentsDelta)
        previous.lastTime = time
      } else {
        records.push({
          type: 'tool-call-chunks',
          time0: time,
          index: chunk.index,
          dt: [],
          id: chunk.id,
          ...Object.hasOwn(chunk, 'name') ? { name: chunk.name } : {},
          args: [chunk.argumentsDelta],
          lastTime: time,
        })
      }
      return
    }
    case 'block-start':
    case 'block-end':
    case 'usage':
    case 'finish':
      records.push({ type: 'chunk', time, chunk: freezeRawChunk(chunk) })
      return
    /* v8 ignore next -- closed StreamChunk union */
    default:
      assertNever(chunk, 'SessionAssistantStreamAccumulator.accept')
  }
}

/** Materialize an immutable JSON snapshot of accumulated compact records for a reconnect baseline. */
function snapshotCompactRecords(records: readonly CompactRecord[]): readonly JsonValue[] {
  const out: JsonValue[] = records.map((record): JsonValue => {
    if (record.type === 'chunk') {
      return Object.freeze({ type: 'chunk', time: record.time, chunk: record.chunk as JsonValue })
    }
    if (record.type === 'tool-call-chunks') {
      return Object.freeze({
        type: 'tool-call-chunks',
        time0: record.time0,
        index: record.index,
        dt: deepFreeze([...record.dt]),
        id: record.id,
        ...Object.hasOwn(record, 'name') ? { name: record.name } : {},
        args: deepFreeze([...record.args]),
      })
    }
    return Object.freeze({
      type: record.type,
      time0: record.time0,
      index: record.index,
      dt: deepFreeze([...record.dt]),
      texts: deepFreeze([...record.texts]),
    })
  })
  return Object.freeze(out)
}

/**
 * Folds dense Agent frames and materializes one shared immutable reconnect
 * baseline per accepted revision.
 */
export class SessionAssistantStreamAccumulator {
  private activeAttempt: MutableAttempt | undefined
  private revision = 0
  private snapshotValue: SessionAssistantStreamBaseline = EMPTY_BASELINE
  private dirty = false

  /**
   * Fold one trusted frame from the current attached Agent lifecycle.
   * @param frame - next dense process-local Assistant frame.
   * @param durableCursor - last committed Session seq when this frame was observed.
   */
  accept(frame: AssistantStreamFrame, durableCursor: SessionSeqCursor): void {
    if (frame.type === 'start' && frame.revision === 1 && this.revision !== 0) {
      this.activeAttempt = undefined
      this.revision = 0
    }
    if (frame.revision !== this.revision + 1) {
      this.activeAttempt = undefined
      this.revision = frame.revision
      this.dirty = true
      return
    }
    this.revision = frame.revision
    switch (frame.type) {
      case 'start':
        this.activeAttempt = {
          attemptId: frame.attemptId,
          startedAfterSeq: durableCursor,
          turn: frame.turn,
          step: frame.step,
          records: [],
          nextIndex: 0,
        }
        break
      case 'chunk': {
        const attempt = this.activeAttempt
        if (attempt === undefined
          || attempt.attemptId !== frame.attemptId
          || frame.index !== attempt.nextIndex) {
          this.activeAttempt = undefined
          break
        }
        appendCompactChunk(attempt.records, frame.time, frame.chunk)
        attempt.nextIndex += 1
        break
      }
      case 'end':
        this.activeAttempt = undefined
        break
    }
    this.dirty = true
  }

  /**
   * Read the cached reconnect baseline, materializing it after a state change.
   * @returns the identity-stable baseline for the latest accepted revision.
   */
  snapshot(): SessionAssistantStreamBaseline {
    if (!this.dirty) return this.snapshotValue
    this.snapshotValue = {
      revision: this.revision,
      ...this.activeAttempt === undefined ? {} : {
        activeAttempt: {
          attemptId: this.activeAttempt.attemptId,
          startedAfterSeq: this.activeAttempt.startedAfterSeq,
          turn: this.activeAttempt.turn,
          step: this.activeAttempt.step,
          nextIndex: this.activeAttempt.nextIndex,
          stream: snapshotCompactRecords(this.activeAttempt.records),
        },
      },
    }
    this.dirty = false
    return this.snapshotValue
  }
}
