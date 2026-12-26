/**
 * Property-based tests for the Session event log (the property-testing Agent Note).
 *
 * Generates arbitrary event logs and asserts the derivation invariants the
 * agent loop and replay depend on: deriveMessages is deterministic and
 * replay-from-seed reproduces it; seq is strictly monotonic; non-message
 * events never affect derived history.
 */

import { describe, expect, it } from 'vitest'
import fc from 'fast-check'
import { brandString } from '@deepseek-ai/dsh-brand'
import { createUserMessage, type ToolCallId , createMessage, createToolResultMessage } from '@deepseek-ai/dsh-llm'
import {
  decodeSeqRanges,
  encodeSeqRanges,
  Session,
  SessionLogOffset,
  SessionSeq,
  TOOL_NOT_STARTED,
  TOOL_OUTCOME_UNKNOWN,
  type SessionEvent,
  type SessionEventInput,
  type SessionId,
} from '@deepseek-ai/dsh-session'
import type { SessionEventMap, SessionEventType, SurfaceIntent } from '@deepseek-ai/dsh-session'
import { openTurnClosers } from '../src/repair.ts'

// Each arbitrary supplies its own surface intent; `build` must not synthesize
// one or the property would fail to exercise malformed fixture choices.
type Appendable = {
  [T in SessionEventType]: { type: T; data: SessionEventMap[T]; intent?: SurfaceIntent }
}[SessionEventType]

const textContentArb = fc.array(
  fc.record({ type: fc.constant<'text'>('text'), text: fc.string() }),
  { maxLength: 3 },
)

// A message-producing event (these DO affect derived history). Each carries an
// explicit `surfaceOp: 'append'` intent — the marker the real loop passes.
const messageEventArb: fc.Arbitrary<Appendable> = fc.oneof(
  textContentArb.map((content): Appendable => ({ type: 'user/message', data: createUserMessage({
    content, source: { kind: 'user' },
  }), intent: { surfaceOp: 'append' } })),
  textContentArb.map((content): Appendable => ({
    type: 'assistant/message',
    data: {
      turn: 1,
      step: 1,
      stream: [],
      message: createMessage({
        role: 'assistant',
        content,
        source: { kind: 'model', provider: 'mock', model: 'mock' },
      }),
    },
    intent: { surfaceOp: 'append' },
  })),
  textContentArb.map((content): Appendable => ({
    type: 'assistant/message',
    data: {
      turn: 1,
      step: 1,
      stream: [],
      message: createMessage({
        role: 'assistant',
        content,
        source: { kind: 'model', provider: 'mock', model: 'mock' },
      }),
      usage: { inputTokens: 1, outputTokens: 1 },
    },
    intent: { surfaceOp: 'append' },
  })),
  fc.record({ id: fc.string({ minLength: 1 }), content: textContentArb, isError: fc.boolean() })
    .map((r): Appendable => ({ type: 'tool/result', data: {
      turn: 1, step: 1,
      message: createToolResultMessage({
        callId: brandString<ToolCallId>(r.id),
        content: r.content,
        isError: r.isError,
      }),
    }, intent: { surfaceOp: 'append' } })),
)

// A non-message event (trace/replay data — must NOT affect derived history).
const nonMessageEventArb: fc.Arbitrary<Appendable> = fc.oneof(
  fc.constant<Appendable>({ type: 'turn/start', data: { turn: 1 } }),
  fc.constant<Appendable>({ type: 'turn/end', data: { turn: 1, reason: { kind: 'completed' } } }),
  fc.constant<Appendable>({ type: 'step/start', data: { turn: 1, step: 1 } }),
  fc.constant<Appendable>({ type: 'step/end', data: { turn: 1, step: 1 } }),
  fc.string().map((text): Appendable => ({
    type: 'assistant/attempt',
    data: { turn: 1, step: 1, stream: [{ type: 'text-chunks', time0: 1, index: 0, dt: [], texts: [text] }] },
  })),
)

const anyEventArb = fc.oneof(messageEventArb, nonMessageEventArb)
const logArb = fc.array(anyEventArb, { maxLength: 25 })

let counter = 0
function build(events: Appendable[]): Session {
  const session = Session.create(brandString<SessionId>(`prop-${counter++}`))
  for (const e of events) {
    // Forward the generated intent verbatim; non-surface events carry none.
    if (e.intent !== undefined) session.append(e.type, e.data, e.intent)
    else session.append(e.type, e.data)
  }
  return session
}

describe('Session properties', () => {
  it('deriveMessages is deterministic (same log → identical derivation)', () => {
    fc.assert(fc.property(logArb, (events) => {
      const a = build(events)
      expect(a.deriveMessages()).toEqual(a.deriveMessages())
    }))
  })

  it('seq is strictly monotonic and zero-based contiguous', () => {
    fc.assert(fc.property(logArb, (events) => {
      const session = build(events)
      session.snapshotEvents().forEach((event, i) => { expect(event.seq).toBe(i) })
      expect(session.seq).toBe(events.length)
    }))
  })

  it('replay-from-seed reproduces the derivation identically', () => {
    fc.assert(fc.property(logArb, (events) => {
      const original = build(events)
      const replayed = Session.create(brandString<SessionId>(`replay-${counter++}`), original.snapshotEvents())
      expect(replayed.deriveMessages()).toEqual(original.deriveMessages())
      // Every explicit replay grows by exactly one log-only boundary.
      expect(replayed.snapshotEvents().slice(0, original.seq)).toEqual(original.snapshotEvents())
      expect(replayed.seq).toBe(original.seq + 1)
    }))
  })

  it('replaying a log that already ends in end-seed adds no further marker', () => {
    fc.assert(fc.property(logArb, (events) => {
      const original = build(events)
      const once = Session.create(brandString<SessionId>(`idem-a-${counter++}`), original.snapshotEvents())
      const twice = Session.create(brandString<SessionId>(`idem-b-${counter++}`), once.snapshotEvents())
      // Lazy resume makes browsing a pickup, so this must not grow per open.
      expect(twice.snapshotEvents()).toEqual(once.snapshotEvents())
    }))
  })

  it('rejects an inherited marker anywhere in an unseeded snapshot or restore', () => {
    fc.assert(fc.property(logArb, (events) => {
      const source = build(events)
      const log: SessionEvent[] = [
        ...source.snapshotEvents(),
        { type: 'session/end-seed', seq: SessionSeq(source.seq), time: 1, data: { inherited: true } },
      ]
      const error = 'unseeded session cannot contain an inherited seed marker'
      expect(() => Session.create(source.id, log, source.header)).toThrow(error)
      expect(() => Session.fromRestore(source.id, log, source.header, SessionLogOffset(0), 'detached')).toThrow(error)
    }))
  })

  it('rejects inherited markers after an unmarked cut in snapshots and restores', () => {
    fc.assert(fc.property(logArb, (events) => {
      const source = build(events)
      const header = { ...source.header, isSeeded: true }
      const cut = source.seq
      const log: SessionEvent[] = [
        ...source.snapshotEvents(),
        { type: 'session/end-seed', seq: SessionSeq(cut), time: 1, data: {} },
        { type: 'session/end-seed', seq: SessionSeq(cut + 1), time: 2, data: { inherited: true } },
      ]
      expect(() => Session.create(source.id, log, header, cut)).toThrow('mark its inherited cut')
      expect(() => Session.fromRestore(source.id, log, header, cut, 'detached')).toThrow('final inherited marker')
    }))
  })

  it('non-message events never affect derived history (any interleaving)', () => {
    fc.assert(fc.property(
      fc.array(messageEventArb, { maxLength: 12 }),
      fc.array(nonMessageEventArb, { maxLength: 12 }),
      // An arbitrary merge of the two streams that PRESERVES each stream's
      // relative order (a random interleaving, not a fixed alternation).
      fc.infiniteStream(fc.boolean()),
      (messages, noise, pick) => {
        const clean = build(messages).deriveMessages()
        const interleaved: Appendable[] = []
        let mi = 0
        let ni = 0
        const picker = pick[Symbol.iterator]()
        while (mi < messages.length || ni < noise.length) {
          // take from noise when chosen and available, else from messages
          const takeNoise = ni < noise.length && (mi >= messages.length || picker.next().value === true)
          if (takeNoise) { interleaved.push(noise[ni]!); ni++ }
          else { interleaved.push(messages[mi]!); mi++ }
        }
        const withNoise = build(interleaved).deriveMessages()
        expect(withNoise).toEqual(clean)
      },
    ))
  })

  it('every derived message has a known role and is frozen (append-only contract)', () => {
    fc.assert(fc.property(logArb, (events) => {
      const session = build(events)
      const messages = session.deriveMessages()
      const before = structuredClone(session.snapshotEvents())
      for (const m of messages) {
        expect(['user', 'assistant', 'system', 'tool']).toContain(m.role)
        // Derived messages are frozen shared projections: mutation THROWS
        // (strict mode) instead of relying on per-call clones for isolation.
        expect(Object.isFrozen(m)).toBe(true)
        expect(() => { (m.content as unknown as { type: string; text?: string }[]).push({ type: 'text', text: 'mutation' }) }).toThrow(TypeError)
      }
      expect(session.snapshotEvents()).toEqual(before)
    }))
  })

  it('batch append is atomic on mixed valid/invalid inputs and isolates post-append caller mutations', () => {
    fc.assert(fc.property(
      fc.array(messageEventArb, { minLength: 1, maxLength: 6 }),
      fc.array(fc.string({ maxLength: 20 }), { minLength: 1, maxLength: 5 }),
      (prefix, batchTexts) => {
        const session = build(prefix)
        const snapshotBefore = structuredClone(session.snapshotEvents())
        const messagesBefore = structuredClone(session.deriveMessages())

        // A sparse batch or a batch containing a non-JSON-serializable value must reject atomically.
        const sparse = new Array<SessionEventInput>(batchTexts.length + 1)
        sparse[0] = ['turn/start', { turn: 1 }]
        expect(() => session.append(sparse)).toThrow()
        expect(session.seq).toBe(snapshotBefore.length)
        expect(session.snapshotEvents()).toEqual(snapshotBefore)
        expect(session.deriveMessages()).toEqual(messagesBefore)

        const poisoned: SessionEventInput[] = [
          ['turn/start', { turn: 2 }],
          [
            'user/message',
            createUserMessage({
              content: [{ type: 'text', text: batchTexts[0]! }],
              source: { kind: 'user' },
            }),
            { surfaceOp: 'append' },
          ],
          // Invalid NaN inside turn number must abort the entire batch before committing earlier items.
          ['turn/end', { turn: Number.NaN, reason: { kind: 'completed' } }],
        ]
        expect(() => session.append(poisoned)).toThrow()
        expect(session.seq).toBe(snapshotBefore.length)
        expect(session.snapshotEvents()).toEqual(snapshotBefore)

        // Valid batch commits contiguously and detaches from caller-owned input objects.
        const mutablePayloads = batchTexts.map(text => structuredClone(createUserMessage({
          content: [{ type: 'text', text }],
          source: { kind: 'user' },
        })))
        const committed = session.append(
          mutablePayloads.map((data): SessionEventInput => ['user/message', data, { surfaceOp: 'append' }]),
        )
        const committedCopy = structuredClone(committed)
        for (const payload of mutablePayloads) {
          payload.content.push({ type: 'text', text: 'mutated-after-append' })
        }
        expect(committed.map(e => e.seq)).toEqual(batchTexts.map((_, i) => snapshotBefore.length + i))
        expect(session.snapshotEvents().slice(snapshotBefore.length)).toEqual(committedCopy)
      },
    ), { numRuns: 100 })
  })

  it('openTurnClosers is idempotent, contiguous, and classifies started vs unstarted tool calls', () => {
    const opArb = fc.array(
      fc.oneof(
        fc.constant({ kind: 'turn/start' as const }),
        fc.constant({ kind: 'step/start' as const }),
        fc.record({ kind: fc.constant('assistant/tool-call' as const), callId: fc.constantFrom('c1', 'c2', 'c3') }),
        fc.record({ kind: fc.constant('tool/call' as const), callId: fc.constantFrom('c1', 'c2', 'c3') }),
        fc.record({ kind: fc.constant('tool/result' as const), callId: fc.constantFrom('c1', 'c2', 'c3') }),
        fc.constant({ kind: 'step/end' as const }),
        fc.constant({ kind: 'turn/end' as const }),
      ),
      { maxLength: 30 },
    )
    fc.assert(fc.property(opArb, fc.constantFrom<'interrupted' | 'forked'>('interrupted', 'forked'), (ops, causeKind) => {
      const events: SessionEvent[] = []
      let seq = 0
      let turn = 0
      let step = 0
      let inTurn = false
      let inStep = false
      const pending = new Map<string, boolean>()

      for (const op of ops) {
        if (op.kind === 'turn/start' && !inTurn) {
          inTurn = true; turn += 1; step = 0; pending.clear()
          events.push({ type: 'turn/start', seq: SessionSeq(seq++), time: seq, data: { turn } })
        } else if (op.kind === 'step/start' && inTurn && !inStep) {
          inStep = true; step += 1
          events.push({ type: 'step/start', seq: SessionSeq(seq++), time: seq, data: { turn, step } })
        } else if (op.kind === 'assistant/tool-call' && inTurn && inStep) {
          pending.set(op.callId, false)
          events.push({
            type: 'assistant/message', seq: SessionSeq(seq++), time: seq, surfaceOp: 'append',
            data: {
              turn, step, stream: [],
              message: createMessage({
                role: 'assistant',
                content: [{ type: 'tool-call', id: brandString<ToolCallId>(op.callId), name: 't', arguments: '{}' }],
                source: { kind: 'model', provider: 'm', model: 'm' },
              }),
            },
          })
        } else if (op.kind === 'tool/call' && inTurn && inStep) {
          if (pending.has(op.callId)) pending.set(op.callId, true)
          events.push({
            type: 'tool/call', seq: SessionSeq(seq++), time: seq,
            data: { turn, step, callId: brandString<ToolCallId>(op.callId), name: 't', arguments: '{}' },
          })
        } else if (op.kind === 'tool/result' && inTurn && inStep) {
          pending.delete(op.callId)
          events.push({
            type: 'tool/result', seq: SessionSeq(seq++), time: seq, surfaceOp: 'append',
            data: {
              turn, step,
              message: createToolResultMessage({ callId: brandString<ToolCallId>(op.callId), content: [{ type: 'text', text: 'ok' }], isError: false }),
            },
          })
        } else if (op.kind === 'step/end' && inTurn && inStep) {
          inStep = false; pending.clear()
          events.push({ type: 'step/end', seq: SessionSeq(seq++), time: seq, data: { turn, step } })
        } else if (op.kind === 'turn/end' && inTurn && !inStep) {
          inTurn = false; pending.clear()
          events.push({ type: 'turn/end', seq: SessionSeq(seq++), time: seq, data: { turn, reason: { kind: 'completed' } } })
        }
      }

      const cause = { kind: causeKind } as const
      const closers = openTurnClosers(events, cause)
      if (!inTurn) {
        expect(closers).toEqual([])
        return
      }
      const combined = [...events, ...closers]
      expect(combined.map(e => e.seq)).toEqual(combined.map((_, i) => i))
      expect(openTurnClosers(combined, cause)).toEqual([])
      const lastTime = events.at(-1)!.time
      for (const closer of closers) expect(closer.time).toBe(lastTime)

      const toolResults = closers.filter((e): e is SessionEvent<'tool/result'> => e.type === 'tool/result')
      expect(toolResults.map(r => r.data.message.toolCallId)).toEqual([...pending.keys()])
      for (const result of toolResults) {
        const started = pending.get(result.data.message.toolCallId) === true
        expect(result.data.error?.code).toBe(started ? TOOL_OUTCOME_UNKNOWN : TOOL_NOT_STARTED)
      }
    }), { numRuns: 200 })
  })

  it('encodeSeqRanges and decodeSeqRanges form a lossless bounded round-trip', () => {
    fc.assert(fc.property(fc.array(fc.nat(500), { maxLength: 60 }), (raw) => {
      const seqs = raw.map(SessionSeq)
      const encoded = encodeSeqRanges(seqs)
      expect(encoded.length).toBeLessThanOrEqual(seqs.length)
      expect(decodeSeqRanges(encoded)).toEqual(seqs)
    }), { numRuns: 300 })

    fc.assert(fc.property(
      fc.uniqueArray(fc.nat(500), { maxLength: 60 }).map(xs => xs.sort((a, b) => a - b)),
      (sorted) => {
        const seqs = sorted.map(SessionSeq)
        const encoded = encodeSeqRanges(seqs)
        expect(encoded.length).toBeLessThanOrEqual(seqs.length)
        expect(decodeSeqRanges(encoded, seqs.length)).toEqual(seqs)
        if (seqs.length > 0) {
          expect(() => decodeSeqRanges(encoded, seqs.length - 1)).toThrow(TypeError)
        }
      },
    ), { numRuns: 300 })
  })
})
