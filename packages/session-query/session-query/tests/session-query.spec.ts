import { createUserMessage, createMessage } from '@deepseek-ai/dsh-llm'
import type { ContextFormed, MessageSource } from '@deepseek-ai/dsh-llm'
import fc from 'fast-check'
import { describe, expect, it, vi } from 'vitest'
import { brandString } from '@deepseek-ai/dsh-brand'
import { Context } from '@deepseek-ai/cordis'
import SessionStore, { SessionLogOffset, SessionSeq, SESSION_FORMAT_VERSION, type SessionId } from '@deepseek-ai/dsh-session'
import SessionProjectionRegistry from '@deepseek-ai/dsh-session-projection'
import type { SessionEvent, SessionHeader, SessionId as SessionIdType } from '@deepseek-ai/dsh-session'
import SessionPersistence, {
  SessionFormatUnsupportedError,
  SessionPersistenceCorruptionError,
  SessionPersistenceNotFoundError,
  type SessionPersistenceRevision,
  SessionReadOnlyError,
} from '@deepseek-ai/dsh-session-persistence'
import type {
  SessionAccess,
  SessionHandle,
  SessionHandleReadOptions,
  SessionHandleReadResult,
  SessionPersistenceSnapshot,
} from '@deepseek-ai/dsh-session-persistence'
import SessionQueryEngine, {
  SESSION_QUERY_DEFAULT_PERSISTED_INSPECT_CONCURRENCY,
  type SessionEventSurface,
  type SessionEventWindow,
  type SessionQueryErrorCode,
} from '@deepseek-ai/dsh-session-query'
import type { SessionTitleProviderId } from '@deepseek-ai/dsh-session-title/types'
import { SessionTitleService } from '@deepseek-ai/dsh-session-title'
import { TestSessionQueryEngine } from './test-service.ts'

declare module '@deepseek-ai/dsh-llm' {
  interface MessageSourceMap {
    'test': { kind: 'test' } & ContextFormed
  }
}

type CheckpointSource = Extract<MessageSource, { readonly kind: 'compact-checkpoint' }>

/** Build a typed checkpoint source for a query fixture without owning compaction. */
function checkpointSource(compactionId: string): CheckpointSource {
  return { kind: 'compact-checkpoint', compactionId: compactionId as CheckpointSource['compactionId'] }
}

const TITLE_SERVICE_CONFIG = { fallbackMaxWords: 8, fallbackMaxBytes: 64, maxTitleBytes: 256 }

function header(id: string, createdAt = 1, extra: Partial<SessionHeader> = {}): SessionHeader {
  return { version: SESSION_FORMAT_VERSION, id: brandString<SessionId>(id), createdAt, isSeeded: false, ...extra }
}

function eventLog(text = 'hello'): SessionEvent[] {
  return [{
    type: 'user/message',
    seq: SessionSeq(0),
    time: 10,
    data: createUserMessage({
      content: [{ type: 'text', text }], source: { kind: 'user' },
    }),
    surfaceOp: 'append',
  }]
}

class TestHandle implements SessionHandle {
  readonly inheritedEventCount = SessionLogOffset(0)

  constructor(
    readonly id: SessionIdType,
    readonly header: SessionHeader,
    readonly access: SessionAccess,
  ) {}

  read(offset = 0, length?: number, options?: SessionHandleReadOptions): Promise<SessionHandleReadResult> {
    TestPersistence.readCalls.push(this.id)
    TestPersistence.readSignals.push(options?.signal)
    const slice = (events: SessionEvent[]): SessionEvent[] => {
      const from = events.filter(event => event.seq >= offset)
      return length === undefined ? from : from.slice(0, length)
    }
    if (TestPersistence.readOverride !== undefined) {
      return TestPersistence.readOverride(this.id, options?.signal).then(loaded => ({
        eventState: 'detached', events: structuredClone(slice(loaded.events)),
      } as const))
    }
    if (TestPersistence.readFailure !== undefined) return rejectUnknown(TestPersistence.readFailure)
    const entry = TestPersistence.entries.get(this.id)
    if (entry === undefined) return Promise.reject(new SessionPersistenceNotFoundError(this.id))
    const result = structuredClone(entry.events)
    TestPersistence.readEffect?.()
    TestPersistence.readEffect = undefined
    return Promise.resolve({ eventState: 'detached', events: slice(result) })
  }

  append(events: readonly SessionEvent[]): Promise<void> {
    if (this.access === 'read') return Promise.reject(new SessionReadOnlyError(this.id, 'append'))
    const entry = TestPersistence.entries.get(this.id)
    if (entry === undefined) return Promise.reject(new SessionPersistenceNotFoundError(this.id))
    entry.events.push(...structuredClone(events))
    return Promise.resolve()
  }

  flush(): Promise<void> {
    if (this.access === 'read') return Promise.reject(new SessionReadOnlyError(this.id, 'flush'))
    return Promise.resolve()
  }

  close(): Promise<void> {
    return Promise.resolve()
  }

  [Symbol.asyncDispose](): Promise<void> {
    return this.close()
  }
}

function entryRevision(entry: { events: SessionEvent[] }): SessionPersistenceRevision {
  return brandString<SessionPersistenceRevision>(`events:${entry.events.length}`)
}

class TestPersistence extends SessionPersistence {
  static entries = new Map<SessionIdType, { meta: SessionHeader; events: SessionEvent[] }>()
  static statOverride: ((signal?: AbortSignal) => Promise<SessionPersistenceSnapshot | undefined>) | undefined
  static statSignals: Array<AbortSignal | undefined> = []
  static listFailure: unknown
  static listOverride: ((signal?: AbortSignal) => Promise<SessionPersistenceSnapshot[]>) | undefined
  static readFailure: unknown
  static readEffect: (() => void) | undefined
  static readOverride: ((
    id: SessionIdType,
    signal?: AbortSignal,
  ) => Promise<{ meta: SessionHeader; events: SessionEvent[] }>) | undefined
  static afterList: (() => void) | undefined
  static listCalls = 0
  static readCalls: SessionIdType[] = []
  static listSignals: Array<AbortSignal | undefined> = []
  static readSignals: Array<AbortSignal | undefined> = []

  static reset(entries: readonly { meta: SessionHeader; events: SessionEvent[] }[] = []): void {
    this.entries = new Map(entries.map(entry => [entry.meta.id, structuredClone(entry)]))
    this.statOverride = undefined
    this.statSignals = []
    this.listFailure = undefined
    this.listOverride = undefined
    this.readFailure = undefined
    this.readEffect = undefined
    this.readOverride = undefined
    this.afterList = undefined
    this.listCalls = 0
    this.readCalls = []
    this.listSignals = []
    this.readSignals = []
  }

  create(header: SessionHeader): Promise<SessionHandle> {
    TestPersistence.entries.set(header.id, { meta: structuredClone(header), events: [] })
    return Promise.resolve(new TestHandle(header.id, structuredClone(header), 'write'))
  }

  // Appends are durable on resolution here; nothing buffers, so the service-wide flush is a no-op.
  async flush(): Promise<void> {}

  open(id: SessionIdType, access: SessionAccess): Promise<SessionHandle> {
    const entry = TestPersistence.entries.get(id)
    if (entry === undefined) return Promise.reject(new SessionPersistenceNotFoundError(id))
    return Promise.resolve(new TestHandle(id, structuredClone(entry.meta), access))
  }

  stat(id: SessionIdType, options?: { signal?: AbortSignal }): Promise<SessionPersistenceSnapshot | undefined> {
    TestPersistence.statSignals.push(options?.signal)
    if (TestPersistence.statOverride !== undefined) return TestPersistence.statOverride(options?.signal)
    const entry = TestPersistence.entries.get(id)
    if (entry === undefined) return Promise.resolve(undefined)
    return Promise.resolve({ header: structuredClone(entry.meta), revision: entryRevision(entry) })
  }

  list(options?: { signal?: AbortSignal }): Promise<readonly SessionPersistenceSnapshot[]> {
    TestPersistence.listCalls += 1
    TestPersistence.listSignals.push(options?.signal)
    if (TestPersistence.listOverride !== undefined) return TestPersistence.listOverride(options?.signal)
    if (TestPersistence.listFailure !== undefined) return rejectUnknown(TestPersistence.listFailure)
    const snapshots = [...TestPersistence.entries.values()].map(entry => ({
      header: structuredClone(entry.meta),
      revision: entryRevision(entry),
    }))
    TestPersistence.afterList?.()
    return Promise.resolve(snapshots)
  }
}

async function liveContext(config: ConstructorParameters<typeof TestSessionQueryEngine>[1] = {}): Promise<Context> {
  const ctx = new Context()
  await ctx.plugin(SessionStore)
  await ctx.plugin(SessionProjectionRegistry)
  await ctx.plugin(TestSessionQueryEngine, config)
  return ctx
}

function expectCode(code: SessionQueryErrorCode): Error {
  return expect.objectContaining({ code }) as Error
}

function rejectUnknown<T>(reason: unknown): Promise<T> {
  // Exercise containment for an implementation that violates the Error rejection convention.
  return Promise.reject(reason) // oxlint-disable-line typescript/prefer-promise-reject-errors
}

interface CancellableQuery {
  name: string
  phases: ('list' | 'stat' | 'read')[]
  run: (ctx: Context, id: SessionIdType, signal: AbortSignal) => Promise<unknown>
}

const cancellableQueries: CancellableQuery[] = [
  { name: 'listSessions', phases: ['list'], run: (ctx, _id, signal) => ctx.sessionQuery.listSessions(signal) },
  { name: 'filterSessions', phases: ['list'], run: (ctx, _id, signal) => ctx.sessionQuery.filterSessions([], signal) },
  { name: 'traceSession', phases: ['list'], run: (ctx, id, signal) => ctx.sessionQuery.traceSession(id, signal) },
  {
    name: 'traceEvent', phases: ['stat', 'read'],
    run: (ctx, sessionId, signal) => ctx.sessionQuery.traceEvent({ sessionId, seq: SessionSeq(0) }, signal),
  },
  {
    name: 'readEvent', phases: ['stat', 'read'],
    run: (ctx, sessionId, signal) => ctx.sessionQuery.readEvent({ sessionId, seq: SessionSeq(0) }, signal),
  },
]

describe.each(cancellableQueries)('$name cancellation', ({ phases, run }) => {
  it('preserves any pre-abort reason without entering persistence', async () => {
    TestPersistence.reset()
    const ctx = await liveContext()
    try {
      await ctx.plugin(TestPersistence)
      await fc.assert(fc.asyncProperty(fc.oneof(fc.jsonValue(), fc.string().map(message => new Error(message))), async (reason) => {
        await expect(run(ctx, header('pre-abort').id, AbortSignal.abort(reason))).rejects.toBe(reason)
      }))
      expect(TestPersistence.listSignals).toEqual([])
      expect(TestPersistence.statSignals).toEqual([])
      expect(TestPersistence.readCalls).toEqual([])
    } finally {
      await ctx.fiber.dispose()
    }
  })

  describe.each(phases)('during %s', (phase) => {
    it.each([true, false])('waits for cleanup and preserves the reason (backend honors abort=%s)', async (honorsAbort) => {
      const entry = { meta: header('cancelled'), events: eventLog() }
      TestPersistence.reset([entry])
      const ctx = await liveContext()
      await ctx.plugin(TestPersistence)
      const controller = new AbortController()
      const reason = new Error('cancelled in flight')
      const started = Promise.withResolvers<AbortSignal | undefined>()
      const observed = Promise.withResolvers<undefined>()
      const cleanup = Promise.withResolvers<undefined>()
      const snapshot = { header: entry.meta, revision: entryRevision(entry) }
      const stall = async (signal?: AbortSignal) => {
        if (honorsAbort) signal?.addEventListener('abort', () => { observed.resolve(undefined) }, { once: true })
        started.resolve(signal)
        await cleanup.promise
        if (honorsAbort) signal?.throwIfAborted()
      }
      if (phase === 'list') {
        TestPersistence.listOverride = async (signal) => {
          await stall(signal)
          return [snapshot]
        }
      } else if (phase === 'stat') {
        TestPersistence.statOverride = async (signal) => {
          await stall(signal)
          return snapshot
        }
      } else {
        TestPersistence.readOverride = async (_id, signal) => {
          await stall(signal)
          return entry
        }
      }

      const settled = vi.fn()
      const pending = run(ctx, entry.meta.id, controller.signal)
      void pending.then(settled, settled)
      const received = await started.promise
      controller.abort(reason)
      try {
        expect(received).toBe(controller.signal)
        if (honorsAbort) await observed.promise
        expect(received?.aborted).toBe(true)
        expect(settled).not.toHaveBeenCalled()
      } finally {
        cleanup.resolve(undefined)
      }
      await expect(pending).rejects.toBe(reason)
      expect(TestPersistence.listSignals).toEqual(phase === 'list' ? [controller.signal] : [])
      expect(TestPersistence.statSignals).toEqual(phase === 'list' ? [] : [controller.signal])
      expect(TestPersistence.readSignals).toEqual(phase === 'read' ? [controller.signal] : [])
    })
  })
})

describe('session-query exact reads', () => {
  it('isolates single-session reads from unrelated entries and listing failures', async () => {
    const attachment = fc.constantFrom(...['before', 'stat', 'missing', 'read', 'never'] as const)
    await fc.assert(fc.asyncProperty(fc.nat(20), fc.string(), attachment, async (count, text, attach) => {
      const target = header('target')
      const events = eventLog(text)
      const others = Array.from({ length: count }, (_, i) => ({ meta: header(`other-${i}`), events: [] }))
      TestPersistence.reset([...others, { meta: target, events: attach === 'never' ? events : [] }])
      TestPersistence.listFailure = new Error('unrelated entry unavailable')
      const ctx = await liveContext()
      try {
        await ctx.plugin(TestPersistence)
        const publish = () => ctx.sessions.create(target.id, { seed: events, meta: { createdAt: target.createdAt } })
        if (attach === 'before') publish()
        if (attach === 'stat' || attach === 'missing') {
          TestPersistence.statOverride = async () => {
            publish()
            if (attach === 'missing') return undefined
            return { header: target, revision: entryRevision({ events: [] }) }
          }
        }
        if (attach === 'read') TestPersistence.readEffect = publish
        const expected = attach === 'never' ? events : [...events, expect.objectContaining({ type: 'session/end-seed' })]
        const read = await ctx.sessionQuery.readSession(target.id)
        expect(read.events).toEqual(expected)
        Object.assign(read.events[0]!, { time: 999 })
        expect((await ctx.sessionQuery.readSession(target.id)).events).toEqual(expected)
        expect(TestPersistence.listCalls).toBe(0)
        expect(TestPersistence.statSignals).toHaveLength({ before: 0, stat: 1, missing: 1, read: 1, never: 2 }[attach])
        expect(TestPersistence.readCalls).toHaveLength({ before: 0, stat: 0, missing: 0, read: 1, never: 2 }[attach])
      } finally {
        await ctx.fiber.dispose()
      }
    }), { examples: [[0, '', 'never'], [1, 'attached', 'missing'], [1, 'attached', 'stat']] })
  })

  it('returns a detached replay-valid full log and rejects a corrupt persisted seed', async () => {
    const valid = header('valid-log', 2)
    const corrupt = header('corrupt-log', 1)
    const validEvents = eventLog('valid')
    const corruptEvents = [{ ...eventLog('bad')[0]!, seq: SessionSeq(1) }]
    TestPersistence.reset([
      { meta: valid, events: validEvents },
      { meta: corrupt, events: corruptEvents },
    ])
    const ctx = await liveContext()
    await ctx.plugin(TestPersistence)

    const snapshot = await ctx.sessionQuery.readSession(valid.id)
    expect(snapshot).toEqual({
      session: valid,
      inheritedEventCount: SessionLogOffset(0),
      events: validEvents,
    })
    Object.assign(snapshot.events[0]!, { time: 999 })
    expect(TestPersistence.entries.get(valid.id)?.events[0]?.time).toBe(10)
    await expect(ctx.sessionQuery.readSession(corrupt.id)).rejects.toThrow('seed event at index 0 has seq 1')
  })

  it('adopts detached messages and keeps the returned header and event envelopes writable', async () => {
    const ctx = await liveContext()
    try {
      const session = ctx.sessions.create(brandString<SessionId>('read-detached'))
      const event = session.append('user/message', createUserMessage({
        content: [{ type: 'text', text: 'detached' }], source: { kind: 'user' },
      }), { surfaceOp: 'append' })
      const clone = vi.spyOn(globalThis, 'structuredClone')
      try {
        const result = await ctx.sessionQuery.readSession(session.id)
        const [copy] = result.events
        if (copy?.type !== 'user/message') throw new Error('missing user message')
        expect(copy).not.toBe(event)
        expect(copy.data).not.toBe(event.data)
        expect(Object.isFrozen(copy.data.content[0])).toBe(true)
        expect(Object.isFrozen(copy)).toBe(false)
        expect(Object.isFrozen(result.session)).toBe(false)
        const messages = clone.mock.calls.filter(([value]) =>
          typeof value === 'object' && value !== null && 'type' in value && value.type === 'user/message')
        expect(messages).toHaveLength(1)
      } finally {
        clone.mockRestore()
      }
    } finally {
      await ctx.fiber.dispose()
    }
  })

  it('reports invalid events before the header and rejects inherited logs missing their marker', async () => {
    const invalid = header('invalid-header', -1)
    const unmarked = header('missing-marker', 1, { isSeeded: true })
    const badJson = header('bad-header-json')
    TestPersistence.reset([
      { meta: invalid, events: [{ ...eventLog()[0]!, seq: SessionSeq(1) }] },
      { meta: unmarked, events: eventLog() },
      { meta: { ...badJson, createdAt: -0 }, events: [] },
    ])
    const ctx = await liveContext()
    try {
      await ctx.plugin(TestPersistence)
      await expect(ctx.sessionQuery.readSession(invalid.id)).rejects.toThrow('seed event at index 0 has seq 1')
      await expect(ctx.sessionQuery.readSession(unmarked.id)).rejects.toThrow(
        'seeded session constructor seed must equal its inherited prefix or mark its inherited cut',
      )
      await expect(ctx.sessionQuery.readSession(badJson.id)).rejects.toThrow('session header is not losslessly JSON-serializable')
    } finally {
      await ctx.fiber.dispose()
    }
  })

  it('preserves lossless JSON rejection for structured-cloneable event data', async () => {
    const ctx = await liveContext()
    const meta = header('invalid-event-json')
    const cycle: object[] = []
    cycle.push(cycle)
    try {
      await ctx.plugin(TestPersistence)
      for (const extra of [undefined, Number.NaN, -0, new Date(), new Array(1), cycle]) {
        const events = eventLog()
        Object.assign(events[0]!, { extra })
        TestPersistence.reset([{ meta, events }])
        await expect(ctx.sessionQuery.readSession(meta.id)).rejects.toThrow(
          'seed event at index 0 is not losslessly JSON-serializable',
        )
      }
    } finally {
      await ctx.fiber.dispose()
    }
  })

  it('prefers a live owner that attaches while its persisted prefix is inspected', async () => {
    const shared = header('attach-during-inspect', 2)
    TestPersistence.reset([{ meta: shared, events: eventLog('persisted') }])
    const ctx = await liveContext()
    await ctx.plugin(TestPersistence)
    TestPersistence.readEffect = () => {
      ctx.sessions.create(shared.id, {
        seed: eventLog('live'),
        meta: { createdAt: shared.createdAt },
      })
    }

    await expect(ctx.sessionQuery.filterEvents(shared.id, []))
      .resolves.toMatchObject([{ sessionId: shared.id, text: 'live' }])
  })

  it('reads the latest title from one live-preferred or persisted log without widening listSessions', async () => {
    const persistedHeader = header('persisted-title', 2)
    const sharedHeader = header('shared-title', 3)
    TestPersistence.reset([
      {
        meta: persistedHeader,
        events: [{
          type: 'session/title',
          seq: SessionSeq(0),
          time: 20,
          data: {
            title: 'Persisted title',
            messageSeqs: [SessionSeq(4)],
            source: { kind: 'fallback' },
          },
        }],
      },
      {
        meta: sharedHeader,
        events: [{
          type: 'session/title',
          seq: SessionSeq(0),
          time: 30,
          data: {
            title: 'Stale durable title',
            messageSeqs: [SessionSeq(1)],
            source: { kind: 'fallback' },
          },
        }],
      },
    ])
    const ctx = await liveContext()
    await ctx.plugin(SessionTitleService, TITLE_SERVICE_CONFIG)
    const shared = ctx.sessions.create(sharedHeader.id, { meta: { createdAt: 3 } })
    shared.append('session/title', {
      title: 'Live title',
      messageSeqs: [SessionSeq(7)],
      source: {
        kind: 'provider',
        provider: brandString<SessionTitleProviderId>('query-test'),
      },
    })
    await ctx.plugin(TestPersistence)

    await expect(ctx.sessionQuery.readTitle(persistedHeader.id)).resolves.toMatchObject({
      title: 'Persisted title', eventSeq: 0, updatedAt: 20,
    })
    await expect(ctx.sessionQuery.readTitle(shared.id)).resolves.toMatchObject({
      title: 'Live title', eventSeq: 0,
    })
    expect(Object.keys((await ctx.sessionQuery.listSessions())[0]!)).toEqual(['header', 'live', 'persisted', 'formatStatus'])
  })

  it('batches unique persisted title observations through one cancellable corpus scan', async () => {
    const first = header('batch-title-first', 1)
    const second = header('batch-title-second', 2)
    const titleEvent = (title: string, time: number): SessionEvent => ({
      type: 'session/title',
      seq: SessionSeq(0),
      time,
      data: {
        title,
        messageSeqs: [],
        source: { kind: 'fallback' },
      },
    })
    TestPersistence.reset([
      { meta: first, events: [titleEvent('First title', 10)] },
      { meta: second, events: [titleEvent('Second title', 20)] },
    ])
    const ctx = await liveContext()
    await ctx.plugin(SessionTitleService, TITLE_SERVICE_CONFIG)
    await ctx.plugin(TestPersistence)
    const signal = new AbortController().signal
    const missing = brandString<SessionId>('batch-title-missing')

    const results = await ctx.sessionQuery.readTitleSnapshots(
      [second.id, first.id, second.id, missing],
      signal,
    )

    expect(results.map(result => [result.sessionId, result.status])).toEqual([
      [second.id, 'fulfilled'],
      [first.id, 'fulfilled'],
      [missing, 'rejected'],
    ])
    expect(results[0]).toMatchObject({ value: { session: second, title: { title: 'Second title' } } })
    expect(results[1]).toMatchObject({ value: { session: first, title: { title: 'First title' } } })
    expect(TestPersistence.listCalls).toBe(1)
    expect(TestPersistence.readCalls).toEqual([second.id, first.id])
    expect(TestPersistence.listSignals).toEqual([signal])
    expect(TestPersistence.readSignals).toEqual([signal, signal])
  })

  it('reads each stored title once in first-occurrence order within the configured concurrency', async () => {
    const requests = fc.array(fc.nat(11), { minLength: 1, maxLength: 30 })
    const limits = fc.option(fc.integer({ min: 1, max: 8 }), { nil: undefined })
    await fc.assert(fc.asyncProperty(requests, limits, async (indices, limit) => {
      const ids = indices.map(index => brandString<SessionId>(`bounded-title-${index}`))
      const unique = [...new Set(ids)]
      TestPersistence.reset(unique.map(id => ({ meta: header(id), events: eventLog(id) })))
      const ctx = await liveContext(limit === undefined ? {} : { persistedReadConcurrency: limit })
      try {
        await ctx.plugin(TestPersistence)
        let active = 0
        let maximum = 0
        TestPersistence.readOverride = async (id) => {
          active += 1
          maximum = Math.max(maximum, active)
          await new Promise<void>(resolve => setImmediate(resolve))
          active -= 1
          return structuredClone(TestPersistence.entries.get(id)!)
        }
        const results = await ctx.sessionQuery.readTitleSnapshots(ids)
        expect(maximum).toBe(Math.min(unique.length, limit ?? SESSION_QUERY_DEFAULT_PERSISTED_INSPECT_CONCURRENCY))
        expect(TestPersistence.listCalls).toBe(1)
        expect(TestPersistence.readCalls).toEqual(unique)
        expect(results.map(result => result.sessionId)).toEqual(unique)
        expect(results.every(result => result.status === 'fulfilled')).toBe(true)
      } finally {
        await ctx.fiber.dispose()
      }
    }), { numRuns: 30, examples: [[[0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11], undefined], [[2, 1, 2], 1]] })
  })

  it('folds and discards each completed log before its worker dequeues another inspection', async () => {
    const entries = Array.from({ length: 5 }, (_, index) => ({
      meta: header(`project-title-${index}`, index),
      events: [],
    }))
    TestPersistence.reset(entries)
    const ctx = await liveContext()
    await ctx.plugin(TestPersistence)
    const timeline: string[] = []
    const releases = new Map<SessionIdType, () => void>()
    TestPersistence.readOverride = id => new Promise((resolve) => {
      timeline.push(`inspect:${id}`)
      releases.set(id, () => {
        const marker = `full-log-marker:${id}`
        const titleEvent = {
          type: 'session/title',
          seq: SessionSeq(1),
          time: 20,
          data: {
            title: `Projected ${id}`,
            get messageSeqs() {
              timeline.push(`project:${id}`)
              return []
            },
            source: { kind: 'fallback' },
          },
        } as unknown as SessionEvent
        resolve({
          meta: entries.find(entry => entry.meta.id === id)!.meta,
          events: [...eventLog(marker), titleEvent],
        })
      })
    })
    const release = (id: SessionIdType): void => {
      const settle = releases.get(id)
      if (settle === undefined) throw new Error(`inspection ${id} has not started`)
      settle()
    }
    const ids = entries.map(entry => entry.meta.id)

    const pending = ctx.sessionQuery.readTitleSnapshots(ids)
    await vi.waitFor(() => { expect(TestPersistence.readCalls).toHaveLength(4) })
    release(ids[0]!)
    await vi.waitFor(() => { expect(TestPersistence.readCalls).toHaveLength(5) })

    // Heap-retention assertions would depend on nondeterministic GC. This ordering
    // is the deterministic guard: a retain-all implementation cannot touch the
    // observable title getter until every inspection has completed.
    expect(timeline.indexOf(`project:${ids[0]}`))
      .toBeLessThan(timeline.indexOf(`inspect:${ids[4]}`))
    for (const id of ids.slice(1)) release(id)
    const results = await pending

    expect(results.map(result => result.sessionId)).toEqual(ids)
    expect(JSON.stringify(results)).not.toContain('full-log-marker:')
    expect(results.every(result => result.status === 'fulfilled')).toBe(true)
  })

  it('passes cancellation into a stalled persisted title batch and rejects with its reason', async () => {
    const persisted = header('stalled-title', 1)
    TestPersistence.reset([{ meta: persisted, events: [] }])
    const ctx = await liveContext()
    await ctx.plugin(TestPersistence)
    const controller = new AbortController()
    const reason = new Error('title deadline')
    let started!: () => void
    const inspectStarted = new Promise<void>((resolve) => { started = resolve })
    TestPersistence.readOverride = (_id, signal) => new Promise((_resolve, reject) => {
      started()
      signal?.addEventListener('abort', () => { reject(reason) }, { once: true })
    })

    const pending = ctx.sessionQuery.readTitleSnapshots([persisted.id], controller.signal)
    await inspectStarted
    controller.abort(reason)

    await expect(pending).rejects.toBe(reason)
    expect(TestPersistence.listSignals).toEqual([controller.signal])
    expect(TestPersistence.readSignals).toEqual([controller.signal])
  })

  it('drains started title inspections after cancellation without starting queued ids', async () => {
    const entries = Array.from({ length: 8 }, (_, index) => ({
      meta: header(`cancel-queued-title-${index}`, index),
      events: eventLog(`queued-${index}`),
    }))
    TestPersistence.reset(entries)
    const persistedReadConcurrency = 2
    const ctx = await liveContext({ persistedReadConcurrency })
    await ctx.plugin(TestPersistence)
    const controller = new AbortController()
    const reason = new Error('cancel queued title batch')
    const releases: Array<() => void> = []
    let abortsObserved = 0
    let inspectionsSettled = 0
    TestPersistence.readOverride = (_id, signal) => new Promise((_resolve, reject) => {
      signal?.addEventListener('abort', () => { abortsObserved += 1 }, { once: true })
      releases.push(() => {
        inspectionsSettled += 1
        reject(reason)
      })
    })

    const pending = ctx.sessionQuery.readTitleSnapshots(
      entries.map(entry => entry.meta.id),
      controller.signal,
    )
    let batchSettled = false
    void pending.then(
      () => { batchSettled = true },
      () => { batchSettled = true },
    )
    await vi.waitFor(() => {
      expect(TestPersistence.readCalls).toHaveLength(persistedReadConcurrency)
    })
    controller.abort(reason)
    await vi.waitFor(() => { expect(abortsObserved).toBe(persistedReadConcurrency) })

    expect(batchSettled).toBe(false)
    expect(TestPersistence.readCalls)
      .toEqual(entries.slice(0, persistedReadConcurrency).map(entry => entry.meta.id))
    for (const release of releases) release()

    await expect(pending).rejects.toBe(reason)
    expect(inspectionsSettled).toBe(persistedReadConcurrency)
    expect(TestPersistence.readCalls)
      .toEqual(entries.slice(0, persistedReadConcurrency).map(entry => entry.meta.id))
  })

  it('passes cancellation into a stalled persisted title listing and rejects with its reason', async () => {
    const persisted = header('stalled-title-list', 1)
    TestPersistence.reset([{ meta: persisted, events: [] }])
    const ctx = await liveContext()
    await ctx.plugin(TestPersistence)
    const controller = new AbortController()
    const reason = new Error('title listing deadline')
    let started!: () => void
    const listStarted = new Promise<void>((resolve) => { started = resolve })
    TestPersistence.listOverride = signal => new Promise((_resolve, reject) => {
      started()
      signal?.addEventListener('abort', () => { reject(reason) }, { once: true })
    })

    const pending = ctx.sessionQuery.readTitleSnapshots([persisted.id], controller.signal)
    await listStarted
    controller.abort(reason)

    await expect(pending).rejects.toBe(reason)
    expect(TestPersistence.listSignals).toEqual([controller.signal])
    expect(TestPersistence.readCalls).toEqual([])
  })

  it('isolates title read and fold failures while preferring a live owner attached during inspection', async () => {
    const attached = header('batch-title-attached', 1)
    const failed = header('batch-title-failed', 2)
    const malformed = header('batch-title-malformed', 3)
    const inspectFailure = new Error('one title inspect failed')
    const malformedTitle = {
      type: 'session/title',
      seq: SessionSeq(0),
      time: 30,
      data: {
        title: 'malformed',
        source: { kind: 'fallback' },
      },
    } as unknown as SessionEvent
    TestPersistence.reset([
      { meta: attached, events: eventLog('stale persisted') },
      { meta: failed, events: [] },
      { meta: malformed, events: [malformedTitle] },
    ])
    const ctx = await liveContext()
    await ctx.plugin(SessionTitleService, TITLE_SERVICE_CONFIG)
    await ctx.plugin(TestPersistence)
    TestPersistence.readOverride = (id) => {
      if (id === failed.id) return Promise.reject(inspectFailure)
      const entry = TestPersistence.entries.get(id)
      if (entry === undefined) return Promise.reject(new Error('missing test session'))
      if (id === attached.id) {
        const session = ctx.sessions.create(attached.id, { meta: { createdAt: attached.createdAt } })
        session.append('session/title', {
          title: 'Attached live title',
          messageSeqs: [],
          source: { kind: 'fallback' },
        })
      }
      return Promise.resolve(structuredClone(entry))
    }

    const results = await ctx.sessionQuery.readTitleSnapshots([
      attached.id,
      failed.id,
      malformed.id,
    ])

    expect(results[0]).toMatchObject({
      status: 'fulfilled',
      value: { session: attached, title: { title: 'Attached live title' } },
    })
    expect(results[1]).toMatchObject({
      sessionId: failed.id,
      status: 'rejected',
      reason: {
        code: 'SESSION_QUERY_PERSISTENCE_FAILED',
        cause: inspectFailure,
      },
    })
    expect(results[2]).toMatchObject({ sessionId: malformed.id, status: 'rejected' })
    if (results[2]?.status !== 'rejected') throw new Error('expected malformed title rejection')
    expect(results[2].reason).toBeInstanceOf(Error)
  })

  it('preserves live batch results across missing persistence, listing failure, and late attachment', async () => {
    const liveOnly = await liveContext()
    const live = liveOnly.sessions.create(brandString<SessionId>('batch-title-live'))
    const missing = brandString<SessionId>('batch-title-no-persistence')

    await expect(liveOnly.sessionQuery.readTitleSnapshots([live.id, live.id])).resolves.toEqual([{
      sessionId: live.id,
      status: 'fulfilled',
      value: { session: live.header },
    }])
    await expect(liveOnly.sessionQuery.readTitleSnapshots([live.id, missing])).resolves.toMatchObject([
      { sessionId: live.id, status: 'fulfilled' },
      { sessionId: missing, status: 'rejected' },
    ])
    await expect(liveOnly.sessionQuery.readTitleSnapshot(missing))
      .rejects.toThrow(expectCode('SESSION_QUERY_SESSION_NOT_FOUND'))

    const persisted = header('batch-title-persisted', 1)
    const late = header('batch-title-late', 2)
    TestPersistence.reset([{ meta: persisted, events: [] }])
    const mixed = await liveContext()
    const mixedLive = mixed.sessions.create(brandString<SessionId>('batch-title-mixed-live'))
    await mixed.plugin(TestPersistence)
    TestPersistence.afterList = () => {
      mixed.sessions.create(late.id, { meta: { createdAt: late.createdAt } })
      TestPersistence.afterList = undefined
    }

    await expect(mixed.sessionQuery.readTitleSnapshots([
      mixedLive.id,
      persisted.id,
      late.id,
    ])).resolves.toMatchObject([
      { sessionId: mixedLive.id, status: 'fulfilled' },
      { sessionId: persisted.id, status: 'fulfilled' },
      { sessionId: late.id, status: 'fulfilled' },
    ])

    TestPersistence.reset()
    TestPersistence.listFailure = new Error('title listing failed')
    const failedList = await liveContext()
    const survivingLive = failedList.sessions.create(brandString<SessionId>('batch-title-list-live'))
    await failedList.plugin(TestPersistence)

    await expect(failedList.sessionQuery.readTitleSnapshots([survivingLive.id, missing]))
      .resolves.toMatchObject([
        { sessionId: survivingLive.id, status: 'fulfilled' },
        {
          sessionId: missing,
          status: 'rejected',
          reason: expectCode('SESSION_QUERY_PERSISTENCE_FAILED'),
        },
      ])
  })

  it('lists live sessions deterministically and returns detached headers', async () => {
    const ctx = await liveContext()
    const older = ctx.sessions.create(brandString<SessionId>('older'), { meta: { createdAt: 1 } })
    ctx.sessions.create(brandString<SessionId>('z'), { meta: { createdAt: 2 } })
    ctx.sessions.create(brandString<SessionId>('a'), { meta: { createdAt: 2 } })

    const records = await ctx.sessionQuery.listSessions()
    expect(records.map(record => record.header.id)).toEqual([brandString<SessionId>('a'), brandString<SessionId>('z'), older.id])
    expect(records.every(record => record.live && !record.persisted)).toBe(true)
    Object.assign(records[2]!.header, { createdAt: 99 })
    expect(older.header.createdAt).toBe(1)
  })

  it('preserves listed format status with live precedence without opening stored logs', async () => {
    const historical = header('format-historical', 1)
    const current = header('format-current', 2)
    const unknown = header('format-unknown', 3)
    const shared = header('format-shared', 4)
    TestPersistence.reset()
    const ctx = await liveContext()
    ctx.sessions.create(shared.id, { meta: { createdAt: shared.createdAt } })
    const liveOnly = ctx.sessions.create(brandString<SessionId>('format-live'), { meta: { createdAt: 5 } })
    await ctx.plugin(TestPersistence)
    const list = vi.spyOn(ctx.sessionPersistence, 'list').mockResolvedValue([
      { header: historical, revision: brandString<SessionPersistenceRevision>('historical'), formatStatus: 'migration-required' },
      { header: current, revision: brandString<SessionPersistenceRevision>('current'), formatStatus: 'current' },
      { header: unknown, revision: brandString<SessionPersistenceRevision>('unknown') },
      { header: shared, revision: brandString<SessionPersistenceRevision>('shared'), formatStatus: 'migration-required' },
    ])
    const stat = vi.spyOn(ctx.sessionPersistence, 'stat')
    const open = vi.spyOn(ctx.sessionPersistence, 'open')
    try {
      const records = await ctx.sessionQuery.listSessions()
      const byId = new Map(records.map(record => [record.header.id, record]))
      expect(byId.get(historical.id)).toMatchObject({ live: false, persisted: true, formatStatus: 'migration-required' })
      expect(byId.get(current.id)).toMatchObject({ live: false, persisted: true, formatStatus: 'current' })
      expect(byId.get(unknown.id)).toMatchObject({ live: false, persisted: true })
      expect(byId.get(unknown.id)).not.toHaveProperty('formatStatus')
      expect(byId.get(shared.id)).toMatchObject({ live: true, persisted: true, formatStatus: 'current' })
      expect(byId.get(liveOnly.id)).toMatchObject({ live: true, persisted: false, formatStatus: 'current' })
      expect(list).toHaveBeenCalledTimes(1)
      expect(stat).not.toHaveBeenCalled()
      expect(open).not.toHaveBeenCalled()
      expect(TestPersistence.readCalls).toEqual([])
    } finally {
      list.mockRestore()
      stat.mockRestore()
      open.mockRestore()
      await ctx.fiber.dispose()
    }
  })

  it('filters sessions symmetrically and owns mutable filter values immediately', async () => {
    const durable = header('durable-filter', 1)
    TestPersistence.reset([{ meta: durable, events: eventLog('durable') }])
    const ctx = await liveContext()
    const live = ctx.sessions.create(brandString<SessionId>('live-filter'), { meta: { createdAt: 2 } })
    live.append(
      'user/message',
      createUserMessage({
        content: [{ type: 'text', text: 'live' }], source: { kind: 'user' },
      }),
      { surfaceOp: 'append' },
    )
    const persistence = await ctx.plugin(TestPersistence)

    const ids = [durable.id]
    const filtered = ctx.sessionQuery.filterSessions([{ kind: 'id', values: ids }])
    ids[0] = live.id
    await expect(filtered).resolves.toEqual([{
      header: durable,
      live: false,
      persisted: true,
    }])

    const surfaces: SessionEventSurface[] = ['current']
    const events = ctx.sessionQuery.filterEvents(live.id, [{ kind: 'surface', values: surfaces }])
    surfaces[0] = 'shadowed'
    await expect(events).resolves.toMatchObject([{ sessionId: live.id, surface: 'current', text: 'live' }])
    await expect(ctx.sessionQuery.filterSessions([{ kind: 'future' } as never]))
      .rejects.toThrow(expectCode('SESSION_QUERY_INVALID_FILTER'))
    await expect(ctx.sessionQuery.filterEvents(live.id, [{ kind: 'future' } as never]))
      .rejects.toThrow(expectCode('SESSION_QUERY_INVALID_FILTER'))
    await persistence.dispose()
  })

  it('classifies current, shadowed, and raw-log-only events through foldSurface', async () => {
    const ctx = await liveContext()
    const session = ctx.sessions.create(brandString<SessionId>('surface'))
    session.append('turn/start', { turn: 1 })
    session.append('step/start', { turn: 1, step: 1 })
    const first = session.append(
      'user/message',
      createUserMessage({
        content: [{ type: 'text', text: 'first' }], source: { kind: 'user' },
      }),
      { surfaceOp: 'append' },
    )
    session.append('assistant/attempt', {
      turn: 1,
      step: 1,
      stream: [{ type: 'text-chunks', time0: 0, index: 0, dt: [], texts: ['draft'] }],
    })
    session.append(
      'user/message',
      createUserMessage({
        content: [{ type: 'text', text: 'replacement' }],
        source: { kind: 'test' },
      }),
      { surfaceOp: { op: 'replace', startSeq: first.seq, endSeq: first.seq }, sourceEventSeqs: [first.seq] },
    )

    expect((await ctx.sessionQuery.listEvents(session.id)).slice(2).map(record => record.surface))
      .toEqual(['shadowed', 'log-only', 'current'])
  })

  it('reads a detached current surface with its raw-log capture boundary', async () => {
    const ctx = await liveContext()
    const session = ctx.sessions.create(brandString<SessionId>('surface-snapshot'), { meta: { cwd: '/work' } })
    const first = session.append(
      'user/message',
      createUserMessage({
        content: [{ type: 'text', text: 'old' }], source: { kind: 'user' },
      }),
      { surfaceOp: 'append' },
    )
    session.append('assistant/attempt', {
      turn: 1,
      step: 1,
      stream: [{ type: 'text-chunks', time0: 0, index: 0, dt: [], texts: ['draft'] }],
    })
    session.append(
      'user/message',
      createUserMessage({
        content: [{ type: 'text', text: 'checkpoint' }], source: checkpointSource('query-compaction-1'),
      }),
      { surfaceOp: { op: 'replace', startSeq: first.seq, endSeq: first.seq }, sourceEventSeqs: [first.seq] },
    )
    const retained = session.append(
      'user/message',
      createUserMessage({
        content: [{ type: 'text', text: 'retained tail' }], source: { kind: 'user' },
      }),
      { surfaceOp: 'append' },
    )
    session.append(
      'user/message',
      createUserMessage({
        content: [{ type: 'text', text: 'latest checkpoint' }], source: checkpointSource('query-compaction-2'),
      }),
      { surfaceOp: { op: 'replace', startSeq: SessionSeq(2), endSeq: retained.seq }, sourceEventSeqs: [SessionSeq(2), retained.seq] },
    )
    session.append(
      'assistant/message',
      {
        stream: [],
        turn: 2, step: 1,
        message: createMessage({
          role: 'assistant',
          content: [{ type: 'text', text: 'latest answer' }],
          source: {
            kind: 'model',
            ...{ provider: 'mock', model: 'mock' },
          },
        }),
      },
      { surfaceOp: 'append' },
    )

    const snapshot = await ctx.sessionQuery.readSurface(session.id)
    expect(snapshot.session).toEqual(session.header)
    expect(snapshot.capturedThroughSeq).toBe(5)
    expect(snapshot.events.map(event => [event.seq, event.type])).toEqual([
      [4, 'user/message'],
      [5, 'assistant/message'],
    ])
    if (snapshot.events[0]?.type !== 'user/message') throw new Error('expected current user message')
    expect(() => {
      (snapshot.events[0]!.data as unknown as { content: unknown[] }).content = []
    }).toThrow()
    Object.assign(snapshot.session, { cwd: '/mutated' })

    const logged = session.eventAt(SessionSeq(4))
    expect(logged?.type === 'user/message' && logged.data.content).toHaveLength(1)
    expect(session.header.cwd).toBe('/work')
  })

  it('returns an empty current surface with a null capture boundary', async () => {
    const ctx = await liveContext()
    const session = ctx.sessions.create(brandString<SessionId>('empty-surface'))
    await expect(ctx.sessionQuery.readSurface(session.id)).resolves.toMatchObject({
      capturedThroughSeq: null,
      events: [],
    })
  })

  it('returns a bounded detached raw-event window and validates the request', async () => {
    const ctx = await liveContext({ readWindowMax: 1 })
    const session = ctx.sessions.create(brandString<SessionId>('window'), { meta: { cwd: '/work' } })
    session.append('turn/start', { turn: 1 })
    for (const text of ['one', 'two', 'three']) {
      session.append(
        'user/message',
        createUserMessage({
          content: [{ type: 'text', text }], source: { kind: 'user' },
        }),
        { surfaceOp: 'append' },
      )
    }

    let result: SessionEventWindow
    const clone = vi.spyOn(globalThis, 'structuredClone')
    try {
      result = await ctx.sessionQuery.readEvent({ sessionId: session.id, seq: SessionSeq(2), before: 1, after: 1 })
      const copies = clone.mock.calls.filter(([value]) => typeof value === 'object' && value !== null && 'seq' in value)
      expect(copies).toHaveLength(3)
    } finally {
      clone.mockRestore()
    }
    expect(result.target).toBe(result.events[1])
    expect([result.startSeq, result.endSeq, result.target.seq]).toEqual([1, 3, 2])
    expect(result.session).toEqual(session.header)
    Object.assign(result.session, { createdAt: -1 })
    if (result.events[0]?.type !== 'user/message') throw new Error('expected user message')
    expect(() => {
      (result.events[0]!.data as { content: unknown[] }).content = []
    }).toThrow()
    expect(session.header.createdAt).not.toBe(-1)
    const logged = session.eventAt(SessionSeq(1))
    expect(logged?.type === 'user/message' && logged.data.content).toHaveLength(1)

    await expect(ctx.sessionQuery.readEvent({ sessionId: session.id, seq: SessionSeq(9) }))
      .rejects.toThrow(expectCode('SESSION_QUERY_EVENT_NOT_FOUND'))
    for (const request of [
      { sessionId: session.id, seq: SessionSeq(0), before: -1 },
      { sessionId: session.id, seq: SessionSeq(0), before: 2 },
      { sessionId: session.id, seq: SessionSeq(0), after: 0.5 },
    ]) {
      await expect(ctx.sessionQuery.readEvent(request)).rejects.toThrow(expectCode('SESSION_QUERY_INVALID_WINDOW'))
    }
  })

  it('merges authoritative persistence with live precedence and detects conflicts', async () => {
    const shared = header('shared', 3, { cwd: '/same' })
    const durable = header('durable', 2)
    TestPersistence.reset([
      { meta: shared, events: eventLog('persisted') },
      { meta: durable, events: eventLog('durable') },
    ])
    const ctx = await liveContext()
    const live = ctx.sessions.create(shared.id, { meta: { createdAt: 3, cwd: '/same' } })
    live.append('turn/start', { turn: 1 })
    live.append(
      'user/message',
      createUserMessage({
        content: [{ type: 'text', text: 'live' }], source: { kind: 'user' },
      }),
      { surfaceOp: 'append' },
    )
    const persistence = await ctx.plugin(TestPersistence)

    expect((await ctx.sessionQuery.listSessions()).map(record => [record.header.id, record.live, record.persisted]))
      .toEqual([[shared.id, true, true], [durable.id, false, true]])
    const liveRead = await ctx.sessionQuery.readEvent({ sessionId: shared.id, seq: SessionSeq(1) })
    expect(liveRead.target.type === 'user/message' && liveRead.target.data.content[0])
      .toMatchObject({ text: 'live' })
    await expect(ctx.sessionQuery.readSurface(shared.id)).resolves.toMatchObject({
      events: [{ data: { content: [{ text: 'live' }] } }],
    })
    await expect(ctx.sessionQuery.readEvent({ sessionId: durable.id, seq: SessionSeq(0) }))
      .resolves.toMatchObject({ session: durable })
    await expect(ctx.sessionQuery.readSurface(durable.id)).resolves.toMatchObject({
      session: durable,
      events: [{ data: { content: [{ text: 'durable' }] } }],
    })

    const sharedEntry = TestPersistence.entries.get(shared.id)!
    sharedEntry.meta = { ...sharedEntry.meta, cwd: '/conflict' }
    await expect(ctx.sessionQuery.listSessions()).rejects.toThrow(expectCode('SESSION_QUERY_SOURCE_CONFLICT'))
    sharedEntry.meta = { ...sharedEntry.meta, cwd: '/same', delegationDepth: 1 }
    await expect(ctx.sessionQuery.listSessions()).rejects.toThrow(expectCode('SESSION_QUERY_SOURCE_CONFLICT'))
    await persistence.dispose()
    await expect(ctx.sessionQuery.listSessions()).resolves.toEqual([
      { header: shared, live: true, persisted: false, formatStatus: 'current' },
    ])
  })

  it('keeps known live reads independent from persistence health', async () => {
    TestPersistence.reset()
    const ctx = await liveContext()
    const live = ctx.sessions.create(brandString<SessionId>('live'))
    live.append('turn/start', { turn: 1 })
    live.append(
      'user/message',
      createUserMessage({
        content: [{ type: 'text', text: 'available' }], source: { kind: 'user' },
      }),
      { surfaceOp: 'append' },
    )
    await ctx.plugin(TestPersistence)
    TestPersistence.listFailure = new Error('list unavailable')
    TestPersistence.readFailure = new Error('inspect unavailable')
    const signal = new AbortController().signal

    await expect(ctx.sessionQuery.listEvents(live.id)).resolves.toHaveLength(2)
    await expect(ctx.sessionQuery.traceEvent({ sessionId: live.id, seq: SessionSeq(1) }, signal))
      .resolves.toMatchObject({ session: { id: live.id }, target: { seq: SessionSeq(1) } })
    await expect(ctx.sessionQuery.readEvent({ sessionId: live.id, seq: SessionSeq(1) }, signal))
      .resolves.toMatchObject({ target: { seq: SessionSeq(1) } })
    expect(TestPersistence.listSignals).toEqual([])
    expect(TestPersistence.readSignals).toEqual([])
    await expect(ctx.sessionQuery.listSessions()).rejects.toThrow(expectCode('SESSION_QUERY_PERSISTENCE_FAILED'))
    expect(TestPersistence.statSignals).toEqual([])
    TestPersistence.statOverride = () => Promise.reject(new Error('stat unavailable'))
    await expect(ctx.sessionQuery.listEvents(brandString<SessionId>('durable'))).rejects.toThrow(expectCode('SESSION_QUERY_PERSISTENCE_FAILED'))
  })

  it('keeps unsupported and corrupt headers outside the corpus while preserving body failures', async () => {
    const durable = header('durable-corrupt')
    const ctx = await liveContext()
    try {
      await ctx.plugin(TestPersistence)
      await fc.assert(fc.asyncProperty(fc.string(), fc.boolean(), async (message, foreign) => {
        TestPersistence.reset([{ meta: durable, events: eventLog() }])
        const corruption = foreign
          ? Object.assign(new Error(message), { name: 'SessionPersistenceCorruptionError' })
          : new SessionPersistenceCorruptionError(message, { cause: new Error('torn final record') })
        for (const error of [corruption, new SessionFormatUnsupportedError(message)]) {
          TestPersistence.statOverride = () => Promise.reject(error)
          await expect(ctx.sessionQuery.readSession(durable.id)).rejects.toMatchObject({
            code: 'SESSION_QUERY_SESSION_NOT_FOUND',
          })
        }
        expect(TestPersistence.readCalls).toEqual([])
        TestPersistence.statOverride = undefined
        TestPersistence.readFailure = corruption
        await expect(ctx.sessionQuery.readSession(durable.id)).rejects.toMatchObject({
          code: 'SESSION_QUERY_CORRUPT_SESSION',
          message: `stored session "${durable.id}" is corrupt: ${message}`,
          cause: corruption,
        })
        expect(TestPersistence.readCalls).toEqual([durable.id])
      }))
    } finally {
      await ctx.fiber.dispose()
    }
  })

  it('reports absent sessions, persisted load failures, and persisted header conflicts', async () => {
    const durable = header('durable')
    TestPersistence.reset([{ meta: durable, events: eventLog() }])
    const ctx = await liveContext()
    await expect(ctx.sessionQuery.listEvents(brandString<SessionId>('absent')))
      .rejects.toThrow(expectCode('SESSION_QUERY_SESSION_NOT_FOUND'))
    await ctx.plugin(TestPersistence)
    await expect(ctx.sessionQuery.listEvents(brandString<SessionId>('absent')))
      .rejects.toThrow(expectCode('SESSION_QUERY_SESSION_NOT_FOUND'))

    TestPersistence.readFailure = 'raw failure'
    await expect(ctx.sessionQuery.listEvents(durable.id))
      .rejects.toThrow(expectCode('SESSION_QUERY_PERSISTENCE_FAILED'))
    TestPersistence.readFailure = undefined
    TestPersistence.statOverride = async () => ({
      header: { ...durable, cwd: '/other' }, revision: brandString<SessionPersistenceRevision>('stat:0'),
    })
    await expect(ctx.sessionQuery.listEvents(durable.id))
      .rejects.toThrow(expectCode('SESSION_QUERY_SOURCE_CONFLICT'))
  })

  it('turns persisted malformed surfaces and direct invalid config into typed errors', async () => {
    const ctx = await liveContext()
    const persisted = header('bad-persisted-surface')
    TestPersistence.reset([{
      meta: persisted,
      events: [{
        type: 'user/message',
        seq: SessionSeq(0),
        time: 1,
        data: createUserMessage({
          content: [{ type: 'text', text: 'hidden' }], source: { kind: 'user' },
        }),
      }] as unknown as SessionEvent[],
    }])
    const persistence = await ctx.plugin(TestPersistence)
    await expect(ctx.sessionQuery.listEvents(persisted.id))
      .rejects.toThrow(expectCode('SESSION_QUERY_INVALID_SURFACE'))
    await persistence.dispose()

    const direct = new Context()
    await direct.plugin(SessionStore)
    expect(new TestSessionQueryEngine(direct)).toBeInstanceOf(SessionQueryEngine)
    for (const config of [
      { readWindowMax: -1 },
      { persistedReadConcurrency: 0 },
      { persistedReadConcurrency: Number.MAX_SAFE_INTEGER + 1 },
      { preparedSessionCacheSize: 0 },
      { preparedSessionCacheSize: Number.MAX_SAFE_INTEGER + 1 },
      { preparedSessionCacheMaxBytes: -1 },
      { preparedSessionCacheMaxBytes: 1.5 },
      { preparedSessionCacheMaxBytes: Number.MAX_SAFE_INTEGER + 1 },
    ]) {
      const invalid = new Context()
      await invalid.plugin(SessionStore)
      expect(() => new TestSessionQueryEngine(invalid, config))
        .toThrow(expectCode('SESSION_QUERY_INVALID_CONFIG'))
    }
  })

  it('exposes caller-owned observation leases through observeSession', async () => {
    const ctx = await liveContext()
    const live = ctx.sessions.create(brandString<SessionId>('observe-live'))

    using observed = await ctx.sessionQuery.observeSession(live.id)

    expect(observed.source).toBe('live')
    expect(observed.header.id).toBe(live.id)
  })

  it('leaves the optional persistence dependency optional', async () => {
    const ctx = new Context()
    await ctx.plugin(SessionStore)
    await ctx.plugin(SessionProjectionRegistry)
    const fiber = await ctx.plugin(TestSessionQueryEngine)
    expect(ctx.sessionQuery).toBeInstanceOf(TestSessionQueryEngine)
    await fiber.dispose()
    expect(ctx.sessionQuery).toBeUndefined()
  })

  it('reuses an unchanged revision only within one persistence instance', async () => {
    const target = header('remount')
    // Every provider returns the same revision because the log always contains one event.
    await fc.assert(fc.asyncProperty(fc.array(fc.string(), { minLength: 2, maxLength: 4 }), async (texts) => {
      const ctx = await liveContext()
      try {
        for (const text of texts) {
          const events = eventLog(text)
          TestPersistence.reset([{ meta: target, events }])
          const persistence = await ctx.plugin(TestPersistence)
          for (let i = 0; i < 2; i++) {
            using observed = await ctx.sessionQuery.observeSession(target.id, { projectionMode: 'none' })
            expect(observed.events).toEqual(events)
          }
          expect(TestPersistence.readCalls).toEqual([target.id])
          expect((await ctx.sessionQuery.readSession(target.id)).events).toEqual(events)
          await persistence.dispose()
          await expect(ctx.sessionQuery.readSession(target.id)).rejects.toThrow(expectCode('SESSION_QUERY_SESSION_NOT_FOUND'))
        }
      } finally {
        await ctx.fiber.dispose()
      }
    }), { numRuns: 20 })
  })
})
