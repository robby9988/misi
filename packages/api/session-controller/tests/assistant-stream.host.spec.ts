import { describe, expect, it, vi } from 'vitest'
import { brandString } from '@deepseek-ai/dsh-brand'
import type { LlmAttemptId, ToolCallId } from '@deepseek-ai/dsh-llm'
import { SessionSeq } from '@deepseek-ai/dsh-session'
import * as values from '@deepseek-ai/dsh-util-values'
import { SessionAssistantStreamAccumulator } from '../src/assistant-stream.ts'

describe('SessionAssistantStreamAccumulator', () => {
  it('replaces stale lifecycles, rejects frame gaps, and caches each baseline', () => {
    const accumulator = new SessionAssistantStreamAccumulator()
    const empty = accumulator.snapshot()
    expect(accumulator.snapshot()).toBe(empty)

    accumulator.accept({
      type: 'start', attemptId: brandString<LlmAttemptId>('stale'), revision: 2, turn: 1, step: 1,
    }, -1)
    expect(accumulator.snapshot()).toEqual({ revision: 2 })

    accumulator.accept({
      type: 'start', attemptId: brandString<LlmAttemptId>('current'), revision: 1, turn: 2, step: 3,
    }, SessionSeq(5))
    expect(accumulator.snapshot()).toMatchObject({
      revision: 1,
      activeAttempt: {
        attemptId: 'current', startedAfterSeq: 5, turn: 2, step: 3, nextIndex: 0, stream: [],
      },
    })

    accumulator.accept({
      type: 'chunk', attemptId: brandString<LlmAttemptId>('other'), revision: 2, index: 0,
      time: 4, chunk: { type: 'text-delta', index: 0, text: 'lost' },
    }, SessionSeq(5))
    expect(accumulator.snapshot()).toEqual({ revision: 2 })

    accumulator.accept({
      type: 'start', attemptId: brandString<LlmAttemptId>('settled'), revision: 3, turn: 2, step: 4,
    }, SessionSeq(8))
    accumulator.accept({
      type: 'chunk', attemptId: brandString<LlmAttemptId>('settled'), revision: 4, index: 0,
      time: 5, chunk: { type: 'text-delta', index: 0, text: 'ok' },
    }, SessionSeq(8))
    const active = accumulator.snapshot()
    expect(active).toMatchObject({
      revision: 4,
      activeAttempt: {
        attemptId: 'settled', startedAfterSeq: 8, nextIndex: 1,
        stream: [{ type: 'text-chunks', time0: 5, index: 0, dt: [], texts: ['ok'] }],
      },
    })
    expect(accumulator.snapshot()).toBe(active)

    accumulator.accept({
      type: 'end', attemptId: brandString<LlmAttemptId>('settled'), revision: 5, index: 1,
      outcome: { kind: 'abandoned' },
    }, SessionSeq(9))
    expect(accumulator.snapshot()).toEqual({ revision: 5 })
  })

  it('compacts text, reasoning, tool-call runs, and raw chunks without cloning already-frozen agent chunks', () => {
    const accumulator = new SessionAssistantStreamAccumulator()
    const attemptId = brandString<LlmAttemptId>('compact')
    const callId = brandString<ToolCallId>('call-1')
    const snapshotSpy = vi.spyOn(values, 'snapshotJsonValue')
    const freezeSpy = vi.spyOn(values, 'deepFreeze')
    try {
      accumulator.accept({ type: 'start', attemptId, revision: 1, turn: 1, step: 1 }, SessionSeq(0))
      const frozenStart = Object.freeze({ type: 'block-start' as const, index: 0, blockType: 'text' as const })
      const frozenText1 = Object.freeze({ type: 'text-delta' as const, index: 0, text: 'hel' })
      const frozenText2 = Object.freeze({ type: 'text-delta' as const, index: 0, text: 'lo' })
      const frozenReason = Object.freeze({ type: 'reasoning-delta' as const, index: 1, text: 'think' })
      const frozenTool1 = Object.freeze({ type: 'tool-call-delta' as const, index: 2, id: callId, name: 'read', argumentsDelta: '{"a":' })
      const frozenTool2 = Object.freeze({ type: 'tool-call-delta' as const, index: 2, id: callId, name: 'read', argumentsDelta: '1}' })
      const frozenToolNoName = Object.freeze({ type: 'tool-call-delta' as const, index: 2, id: callId, argumentsDelta: ' ' })
      const frozenEmptyTool = Object.freeze({ type: 'tool-call-delta' as const, index: 2, id: brandString<ToolCallId>(''), argumentsDelta: 'raw' })
      const mutableFinish = { type: 'finish' as const, reason: { kind: 'stop' as const } }

      const chunks = [
        { time: 10, chunk: frozenStart },
        { time: 11, chunk: frozenText1 },
        { time: 15, chunk: frozenText2 },
        { time: 16, chunk: frozenReason },
        { time: 20, chunk: frozenTool1 },
        { time: 25, chunk: frozenTool2 },
        { time: 26, chunk: frozenToolNoName },
        { time: 27, chunk: frozenEmptyTool },
        { time: 28, chunk: mutableFinish },
      ]
      for (let index = 0; index < chunks.length; index += 1) {
        const entry = chunks[index]!
        accumulator.accept({
          type: 'chunk',
          attemptId,
          revision: index + 2,
          index,
          time: entry.time,
          chunk: entry.chunk,
        }, SessionSeq(0))
      }

      // Only the single mutable raw chunk required snapshotting/freezing; all frozen chunks skipped snapshotJsonValue/deepFreeze.
      expect(snapshotSpy).toHaveBeenCalledTimes(1)
      expect(snapshotSpy).toHaveBeenCalledWith(mutableFinish)
      expect(freezeSpy).toHaveBeenCalledTimes(1)

      const baseline = accumulator.snapshot()
      expect(baseline.activeAttempt?.nextIndex).toBe(chunks.length)
      expect(baseline.activeAttempt?.stream).toEqual([
        { type: 'chunk', time: 10, chunk: frozenStart },
        { type: 'text-chunks', time0: 11, index: 0, dt: [4], texts: ['hel', 'lo'] },
        { type: 'reasoning-chunks', time0: 16, index: 1, dt: [], texts: ['think'] },
        { type: 'tool-call-chunks', time0: 20, index: 2, dt: [5], id: callId, name: 'read', args: ['{"a":', '1}'] },
        { type: 'tool-call-chunks', time0: 26, index: 2, dt: [], id: callId, args: [' '] },
        { type: 'chunk', time: 27, chunk: frozenEmptyTool },
        { type: 'chunk', time: 28, chunk: mutableFinish },
      ])
    } finally {
      snapshotSpy.mockRestore()
      freezeSpy.mockRestore()
    }
  })
})
