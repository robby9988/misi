/** Recovery facts survive JSON checkpoints while positional prices are rebuilt independently. */
import { Context } from '@deepseek-ai/cordis'
import { assembleAssistantStream, createAssistantMessage, createUserMessage, type AssistantStreamRecord, type ContentBlock, type ToolCallId } from '@deepseek-ai/dsh-llm'
import SessionStore, { Session, type SessionId, SessionLogOffset } from '@deepseek-ai/dsh-session'
import SessionProjectionRegistry from '@deepseek-ai/dsh-session-projection'
import type { SessionEvent } from '@deepseek-ai/dsh-session'
import type { ProjectionCheckpoint } from '@deepseek-ai/dsh-session-projection'
import TokenMeter from '@deepseek-ai/dsh-token-meter'
import { describe, expect, it, onTestFinished, vi } from 'vitest'
import { estimateContent, ROLE_OVERHEAD } from '../src/estimate.ts'
import { advanceMeasurement, measurementProjectionDefinition } from '../src/measurement-projection.ts'
import { brandString } from '@deepseek-ai/dsh-brand'

async function harness() {
  const ctx = new Context()
  onTestFinished(() => ctx.fiber.dispose())
  await ctx.plugin(SessionStore)
  await ctx.plugin(SessionProjectionRegistry)
  await ctx.plugin(TokenMeter)
  return ctx
}

function prefix() {
  const session = Session.create(brandString<SessionId>('measurement-checkpoint'))
  session.append('user/message', createUserMessage({ content: [{ type: 'text', text: 'question' }], source: { kind: 'user' } }), { surfaceOp: 'append' })
  session.append('step/start', { turn: 1, step: 1 })
  session.append('request/header', { reason: 'initial', header: { config: { provider: 'test', model: 'test' } } })
  return session
}

function answer(session: Session) {
  session.append('assistant/message', {
    turn: 1, step: 1, stream: [], usage: { inputTokens: 1000, outputTokens: 10 },
    message: createAssistantMessage({ content: [{ type: 'text', text: 'answer' }], source: { provider: 'test', model: 'test' } }),
  }, { surfaceOp: 'append' })
  session.append('step/end', { turn: 1, step: 1 })
}

describe('measurement recovery facts', () => {
  it('restores an open step from JSON and folds only the suffix; cold prices may read the prefix', async () => {
    const ctx = await harness()
    const session = prefix()
    ctx.tokenMeter.measure(session)
    const checkpoint = JSON.parse(JSON.stringify(ctx.sessionProjections.checkpoint(session))) as ProjectionCheckpoint
    const cut = session.seq
    answer(session)
    const expected = ctx.tokenMeter.measure(session)
    const events = session.snapshotEvents()
    const restored = Session.fromRestore(session.id, events, session.header, SessionLogOffset(0), 'detached')
    const apply = vi.spyOn(measurementProjectionDefinition, 'apply')
    onTestFinished(() => { apply.mockRestore() })
    ctx.sessionProjections.hydrate(restored, checkpoint, events.slice(cut), cut)
    expect(apply.mock.calls.map(([, event]) => event.seq)).toEqual(events.slice(cut).map(event => event.seq))
    apply.mockClear()
    const read = vi.spyOn(restored, 'eventAt')
    onTestFinished(() => { read.mockRestore() })
    expect(ctx.tokenMeter.measure(restored)).toEqual({ ...expected, logRevision: restored.seq })
    expect(read).toHaveBeenCalledWith(0)
    expect(apply.mock.calls.map(([, event]) => event.type)).toEqual(['session/end-seed'])
    read.mockClear()
    expect(ctx.tokenMeter.measure(restored)).toEqual({ ...expected, logRevision: restored.seq })
    expect(read).not.toHaveBeenCalled()
    expect(ctx.sessionProjections.snapshot(restored).values).not.toHaveProperty('tokenMeasurement')
  })

  it('keeps unrelated projections and checkpoints available for invalid measurement history', async () => {
    const ctx = await harness()
    const session = ctx.sessions.create()
    const changed: string[] = []
    ctx.sessionProjections.onChanged((_session, key) => { changed.push(key) })
    session.append('assistant/message', {
      turn: 1, step: 1, stream: [], usage: { inputTokens: 1000, outputTokens: 10 },
      message: createAssistantMessage({ content: [{ type: 'text', text: 'answer' }], source: { provider: 'test', model: 'test' } }),
    }, { surfaceOp: 'append' })
    expect(changed).toContain('tokenUsage')
    expect(() => ctx.sessionProjections.snapshot(session)).not.toThrow()
    const checkpoint = ctx.sessionProjections.checkpoint(session)
    expect(() => ctx.sessionProjections.restore(
      JSON.parse(JSON.stringify(checkpoint)) as ProjectionCheckpoint, [], session.seq,
      session.header, session.inheritedEventCount,
    )).not.toThrow()
    expect(() => ctx.tokenMeter.measure(session)).toThrow('no matching step/start event')
    session.append('step/start', { turn: 2, step: 1 })
    expect(() => ctx.sessionProjections.checkpoint(session)).not.toThrow()
    expect(() => ctx.tokenMeter.measure(session)).toThrow('no matching step/start event')
  })

  it('round-trips provider usage without imposing new value or field restrictions', () => {
    const session = prefix()
    const usage = { inputTokens: 1000, outputTokens: -1, providerDetail: { total: 7 } }
    session.append('assistant/message', {
      turn: 1, step: 1, stream: [], usage,
      message: createAssistantMessage({ content: [], source: { provider: 'test', model: 'test' } }),
    }, { surfaceOp: 'append' })
    const state = session.snapshotEvents().reduce(
      (value, event) => measurementProjectionDefinition.apply(value, event),
      measurementProjectionDefinition.init(),
    )
    expect(measurementProjectionDefinition.stateSchema.parse(JSON.parse(JSON.stringify(state)))).toEqual(state)
    expect(state.anchor?.usage).toEqual(usage)
  })

  it('keeps stream decode errors local to measurement with their original error type', async () => {
    const ctx = await harness()
    const session = ctx.sessions.create()
    session.append('step/start', { turn: 1, step: 1 })
    session.append('request/header', { reason: 'initial', header: { config: { provider: 'test', model: 'test' } } })
    const data: unknown = {
      turn: 1, step: 1, usage: { inputTokens: 1000, outputTokens: 10 },
      stream: [{ type: 'unsupported' }],
      message: createAssistantMessage({ content: [], source: { provider: 'test', model: 'test' } }),
    }
    // Durable malformed streams were accepted at this existing append boundary.
    session.append('assistant/message', data as SessionEvent<'assistant/message'>['data'], { surfaceOp: 'append' })
    expect(() => ctx.sessionProjections.snapshot(session)).not.toThrow()
    expect(() => ctx.sessionProjections.checkpoint(session)).not.toThrow()
    expect(() => ctx.tokenMeter.measure(session)).toThrow(Error)
    expect(() => ctx.tokenMeter.measure(session)).toThrow('unreachable variant in assembleAssistantStream')
  })

  it('retains only the step coordinates from diagnostic event fields', () => {
    const session = Session.create(brandString<SessionId>('measurement-step-diagnostics'))
    const data = { turn: -1.5, step: 0.5, diagnostic: 'not measurement state' }
    session.append('step/start', data)
    const state = measurementProjectionDefinition.apply(measurementProjectionDefinition.init(), session.snapshotEvents()[0]!)
    expect(state.stepStart).toEqual({ turn: -1.5, step: 0.5 })
    expect(measurementProjectionDefinition.stateSchema.parse(JSON.parse(JSON.stringify(state)))).toEqual(state)
  })

  it('rebuilds distinct current and successful-call headers after JSON recovery', async () => {
    const ctx = await harness()
    const session = prefix()
    answer(session)
    const anchorHeader = { config: { provider: 'test', model: 'test' } }
    session.append('request/header', {
      reason: 'change', header: { config: { provider: 'test', model: 'next' } },
    })
    const expected = ctx.tokenMeter.measure(session)
    const anchored = ctx.tokenMeter.measure(session, anchorHeader)
    const checkpoint = JSON.parse(JSON.stringify(ctx.sessionProjections.checkpoint(session))) as ProjectionCheckpoint
    const events = session.snapshotEvents()
    const restored = Session.fromRestore(session.id, events, session.header, SessionLogOffset(0), 'detached')
    const recovered = await harness()
    recovered.sessionProjections.hydrate(restored, checkpoint, [], session.seq)
    expect(recovered.tokenMeter.measure(restored)).toEqual({ ...expected, logRevision: restored.seq })
    expect(recovered.tokenMeter.measure(restored, anchorHeader)).toEqual({ ...anchored, logRevision: restored.seq })
    const read = vi.spyOn(restored, 'eventAt')
    onTestFinished(() => { read.mockRestore() })
    recovered.tokenMeter.measure(restored)
    recovered.tokenMeter.measure(restored, anchorHeader)
    expect(read).not.toHaveBeenCalled()
  })

  it('keeps checkpoint fields independent of message count', async () => {
    const ctx = await harness()
    const session = prefix()
    answer(session)
    const initial = ctx.sessionProjections.checkpoint(session).tokenMeasurement!.val
    for (let n = 0; n < 300; n++) {
      session.append('user/message', createUserMessage({ content: [{ type: 'text', text: 'message'.repeat(n + 1) }], source: { kind: 'user' } }), { surfaceOp: 'append' })
    }
    const state = ctx.sessionProjections.checkpoint(session).tokenMeasurement!.val
    expect(state).toEqual(initial)
    expect(measurementProjectionDefinition.stateSchema.parse(JSON.parse(JSON.stringify(state)))).toEqual(state)
    expect(JSON.stringify(state).length).toBeLessThan(200)
    expect(state).toEqual({
      headerSeq: 2, stepStart: null, invalidSeq: null,
      anchor: { headerSeq: 2, assistantTokens: 0, usage: { inputTokens: 1000, outputTokens: 10 } },
    })
  })

  it('preserves immediate synchronous reads before activation', async () => {
    const ctx = new Context()
    onTestFinished(() => ctx.fiber.dispose())
    await ctx.plugin(SessionStore)
    await ctx.plugin(SessionProjectionRegistry)
    const meter = new TokenMeter(ctx)
    const session = prefix()
    answer(session)
    const immediate = meter.measure(session)
    const ready = await harness()
    expect(ready.tokenMeter.measure(session)).toEqual(immediate)
  })

  it('rejects caches and invalid references in persisted measurement state', () => {
    const init = measurementProjectionDefinition.init()
    expect(measurementProjectionDefinition.stateSchema.safeParse({ ...init, surface: [] }).success).toBe(false)
    expect(measurementProjectionDefinition.stateSchema.safeParse({ ...init, headerSeq: -1 }).success).toBe(false)
    const usage = { inputTokens: 10, outputTokens: 2, totalTokens: 12, cacheReadTokens: 3, cacheWriteTokens: 4, reasoningTokens: 1 }
    const state = { ...init, anchor: { headerSeq: null, assistantTokens: 0, usage } }
    expect(measurementProjectionDefinition.stateSchema.parse(state)).toEqual(state)
  })

  it.each([
    ['current', 'missing'], ['anchor', 'missing'],
    ['current', 'other'], ['anchor', 'other'],
    ['current', 'absent'], ['anchor', 'absent'],
  ] as const)('rebuilds measurement for a %s header reference that is %s', async (target, replacement) => {
    const ctx = await harness()
    const session = prefix()
    answer(session)
    session.append('request/header', { reason: 'change', header: { config: { provider: 'test', model: 'next' } } })
    const checkpoint = ctx.sessionProjections.checkpoint(session)
    const expected = ctx.tokenMeter.measure(session)
    const state = measurementProjectionDefinition.stateSchema.parse(checkpoint.tokenMeasurement!.val)
    const seq = replacement === 'missing' ? 999
      : replacement === 'absent' ? null
        : target === 'current' ? state.anchor!.headerSeq : state.headerSeq
    checkpoint.tokenMeasurement!.val = target === 'current'
      ? { ...state, headerSeq: seq }
      : { ...state, anchor: { ...state.anchor!, headerSeq: seq } }
    const restored = await harness()
    restored.sessionProjections.hydrate(session, checkpoint, [], session.seq)
    expect(restored.tokenMeter.measure(session)).toEqual(expected)
    expect(restored.tokenMeter.measure(session)).toEqual(expected)
  })

  it('prices compact and raw assistant streams equivalently to assembleAssistantStream across all block variants', () => {
    const callId = brandString<ToolCallId>('call-1')
    const callId2 = brandString<ToolCallId>('call-2')
    const rawUnknownBlock: unknown = { type: 'future-block', payload: 'abcd' }
    const unknownBlock = rawUnknownBlock as ContentBlock
    const cases: readonly (readonly AssistantStreamRecord[])[] = [
      // Packed runs (open blocks, never closed by block-end)
      [
        { type: 'text-chunks', time0: 1, index: 0, dt: [1], texts: ['hello ', 'world'] },
        { type: 'reasoning-chunks', time0: 3, index: 1, dt: [1], texts: ['think ', 'deep'] },
        { type: 'tool-call-chunks', time0: 5, index: 2, dt: [1], id: callId, name: 'read', args: ['{"a":', '1}'] },
        { type: 'tool-call-chunks', time0: 7, index: 3, dt: [], id: callId2, args: ['{}'] },
      ],
      // Raw chunks (block-start, deltas, closed blocks including custom structural block, stragglers, duplicate block-end, usage, finish)
      [
        { type: 'chunk', time: 1, chunk: { type: 'block-start', index: 0, blockType: 'text' } },
        { type: 'chunk', time: 2, chunk: { type: 'text-delta', index: 0, text: 'raw ' } },
        { type: 'chunk', time: 3, chunk: { type: 'block-end', index: 0, block: { type: 'text', text: 'closed text' } } },
        { type: 'chunk', time: 4, chunk: { type: 'text-delta', index: 0, text: 'ignored-straggler' } },
        { type: 'text-chunks', time0: 5, index: 0, dt: [], texts: ['ignored-run'] },
        { type: 'chunk', time: 6, chunk: { type: 'block-end', index: 0, block: { type: 'text', text: 'second-close-ignored' } } },
        { type: 'chunk', time: 7, chunk: { type: 'reasoning-delta', index: 1, text: 'r1' } },
        { type: 'chunk', time: 8, chunk: { type: 'block-end', index: 1, block: { type: 'reasoning', text: 'closed reason' } } },
        { type: 'reasoning-chunks', time0: 9, index: 1, dt: [], texts: ['ignored-r'] },
        { type: 'chunk', time: 10, chunk: { type: 'reasoning-delta', index: 1, text: 'ignored-r2' } },
        { type: 'chunk', time: 11, chunk: { type: 'tool-call-delta', index: 2, id: callId, name: 'bash', argumentsDelta: '{' } },
        { type: 'chunk', time: 12, chunk: { type: 'tool-call-delta', index: 2, id: callId, argumentsDelta: '}' } },
        { type: 'chunk', time: 13, chunk: { type: 'block-end', index: 2, block: { type: 'tool-call', id: callId, name: 'bash', arguments: '{"cmd":"ls"}' } } },
        { type: 'tool-call-chunks', time0: 14, index: 2, dt: [], id: callId, name: 'bash', args: ['ignored'] },
        { type: 'chunk', time: 15, chunk: { type: 'tool-call-delta', index: 2, id: callId, argumentsDelta: 'ignored' } },
        { type: 'chunk', time: 16, chunk: { type: 'block-end', index: 3, block: unknownBlock } },
        { type: 'chunk', time: 17, chunk: { type: 'usage', usage: { inputTokens: 10, outputTokens: 5 } } },
        { type: 'chunk', time: 18, chunk: { type: 'finish', reason: { kind: 'stop' } } },
      ],
      // Open raw deltas without block-end
      [
        { type: 'chunk', time: 1, chunk: { type: 'text-delta', index: 0, text: 'open text' } },
        { type: 'chunk', time: 2, chunk: { type: 'reasoning-delta', index: 1, text: 'open reasoning' } },
        { type: 'chunk', time: 3, chunk: { type: 'tool-call-delta', index: 2, id: callId, name: 'write', argumentsDelta: '{"x":1}' } },
      ],
      // max-tokens drops both closed and open tool calls (resulting in 0 tokens when nothing else remains)
      [
        { type: 'chunk', time: 1, chunk: { type: 'block-end', index: 0, block: { type: 'tool-call', id: callId, name: 'a', arguments: '{}' } } },
        { type: 'tool-call-chunks', time0: 2, index: 1, dt: [], id: callId2, name: 'b', args: ['{}'] },
        { type: 'chunk', time: 3, chunk: { type: 'finish', reason: { kind: 'max-tokens' } } },
      ],
    ]

    for (const stream of cases) {
      const session = prefix()
      session.append('assistant/message', {
        turn: 1,
        step: 1,
        stream: [...stream],
        usage: { inputTokens: 500, outputTokens: 20 },
        message: createAssistantMessage({ content: [], source: { provider: 'test', model: 'test' } }),
      }, { surfaceOp: 'append' })
      const state = session.snapshotEvents().reduce(
        (acc, event) => advanceMeasurement(acc, event),
        measurementProjectionDefinition.init(),
      )
      const assembled = assembleAssistantStream(stream).blocks()
      const expected = assembled.length === 0 ? 0 : estimateContent(assembled) + ROLE_OVERHEAD
      expect(state.anchor?.assistantTokens).toBe(expected)
    }

    // Invalid chunk variant and unknown open block type preserve BlockAssembler's original errors.
    const rawUnknownChunk: unknown = [{ type: 'chunk', time: 1, chunk: { type: 'unknown-chunk' } }]
    const rawUnknownOpenBlock: unknown = [{ type: 'chunk', time: 1, chunk: { type: 'block-start', index: 0, blockType: 'future-open' } }]
    for (const [stream, pattern] of [
      [rawUnknownChunk as readonly AssistantStreamRecord[], /unreachable variant in BlockAssembler\.push/],
      [rawUnknownOpenBlock as readonly AssistantStreamRecord[], /cannot assemble incomplete block/],
    ] as const) {
      const session = prefix()
      session.append('assistant/message', {
        turn: 1,
        step: 1,
        stream: [...stream],
        usage: { inputTokens: 500, outputTokens: 20 },
        message: createAssistantMessage({ content: [], source: { provider: 'test', model: 'test' } }),
      }, { surfaceOp: 'append' })
      const events = session.snapshotEvents()
      let state = measurementProjectionDefinition.init()
      for (const event of events.slice(0, -1)) state = advanceMeasurement(state, event)
      expect(() => advanceMeasurement(state, events.at(-1)!)).toThrow(pattern)
    }
  })
})
