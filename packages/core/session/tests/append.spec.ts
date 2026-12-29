import fc from 'fast-check'
import { describe, expect, it, onTestFinished } from 'vitest'
import { Context } from '@deepseek-ai/cordis'
import { createUserMessage } from '@deepseek-ai/dsh-llm'
import SessionStore, { Session, type SessionId, SessionSeq, type SessionEventInput } from '@deepseek-ai/dsh-session'
import { brandString } from '@deepseek-ai/dsh-brand'

function message(text: string) {
  return createUserMessage({ content: [{ type: 'text', text }], source: { kind: 'user' } })
}

describe('multiple Session appends', () => {
  it('rejects a hole at any batch position before publishing the log or surface', () => {
    fc.assert(fc.property(fc.nat(12), fc.nat(12), (before, after) => {
      const session = Session.create(brandString<SessionId>('sparse-append'))
      const inputs = new Array<SessionEventInput>(before + after + 1)
      for (let i = 0; i < inputs.length; i++) {
        if (i !== before) inputs[i] = ['user/message', message(String(i)), { surfaceOp: 'append' }]
      }
      expect(() => session.append(inputs)).toThrow(`empty member at index ${before}`)
      expect(session.seq).toBe(0)
      expect(session.surface.nodes).toEqual([])
    }), { numRuns: 32, examples: [[1, 1], [0, 2], [1, 0]] })
  })

  it('reads only surface metadata from event options', () => {
    const session = Session.create(brandString<SessionId>('options-append'))
    const old = session.append('user/message', message('old'), { surfaceOp: 'append' })
    const next = message('new')
    const events = session.append([['user/message', next, old]])
    expect(events[0]?.data).toEqual(next)
    expect(session.deriveMessages()).toEqual([old.data, next])
  })

  it('leaves the log unchanged for empty input and accepts a single array member', () => {
    const session = Session.create(brandString<SessionId>('empty-append'))
    expect(session.append([])).toEqual([])
    expect(session.seq).toBe(0)
    const events = session.append([['turn/start', { turn: 1 }]])
    expect(events).toHaveLength(1)
    expect(events[0]).toMatchObject({ type: 'turn/start', seq: 0, data: { turn: 1 } })
  })

  it('accepts both call forms through an append wrapper', () => {
    const session = Session.create(brandString<SessionId>('wrapped-append'))
    const append = new Proxy(session.append.bind(session), {
      apply: (target, receiver, args): unknown => Reflect.apply(target, receiver, args),
    })
    session.append = append
    expect(session.append('turn/start', { turn: 1 }).seq).toBe(0)
    expect(session.append([['step/start', { turn: 1, step: 1 }]])).toHaveLength(1)
  })

  it('publishes each member after the complete log and surface are committed', async () => {
    const ctx = new Context()
    onTestFinished(async () => { await ctx.fiber.dispose() })
    await ctx.plugin(SessionStore)
    const session = ctx.sessions.create(brandString<SessionId>('observed-append'))
    const observed: number[] = []
    ctx.on('session/event', (current, event) => {
      if (current !== session) return
      expect(current.currentBatchPublication).toBe(event)
      expect(current.seq).toBe(2)
      expect(current.surface.nodes).toEqual([1])
      expect(current.deriveMessages()).toEqual([messageValue])
      observed.push(event.seq)
    })
    const messageValue = message('visible')
    session.append([
      ['turn/start', { turn: 1 }],
      ['user/message', messageValue, { surfaceOp: 'append' }],
    ])
    expect(observed).toEqual([0, 1])
    expect(session.currentBatchPublication).toBeUndefined()
  })

  it('replaces an earlier member in the same append', () => {
    const session = Session.create(brandString<SessionId>('replace-append'))
    const nodes = session.surface.nodes
    const replacement = message('replacement')
    session.append([
      ['user/message', message('original'), { surfaceOp: 'append' }],
      ['user/message', replacement, { surfaceOp: { op: 'replace', startSeq: SessionSeq(0), endSeq: SessionSeq(0) }, sourceEventSeqs: [SessionSeq(0)] }],
    ])
    expect(nodes).toEqual([1])
    expect(session.deriveMessages()).toEqual([replacement])
  })

  it('rejects non-JSON data before publishing any member', () => {
    const session = Session.create(brandString<SessionId>('non-json-append'))
    expect(() => session.append([
      ['turn/start', { turn: 1 }],
      ['turn/start', { turn: Number.NaN }],
    ])).toThrow('session batch member 1 ("turn/start") carries non-JSON-serializable data')
    expect(session.seq).toBe(0)
  })

  it('assigns batch sequences after all payload getters finish appending events', () => {
    fc.assert(fc.property(fc.nat(8), fc.nat(8), (first, second) => {
      const session = Session.create(brandString<SessionId>('getter-append'))
      function appendContext(count: number) {
        for (let i = 0; i < count; i++) session.append('request/context', { provider: 'mock', model: 'mock' })
        return 1
      }
      const events = session.append([
        ['turn/start', { get turn() { return appendContext(first) } }],
        ['step/start', { turn: 1, get step() { return appendContext(second) } }],
      ])
      const count = first + second
      expect(events.map(event => event.seq)).toEqual([count, count + 1])
      expect(session.snapshotEvents().map(event => event.type)).toEqual([
        ...Array.from({ length: count }, () => 'request/context'), 'turn/start', 'step/start',
      ])
    }), { numRuns: 32, examples: [[1, 0], [0, 2], [3, 4]] })
  })

  it('contains a reentrant append while publishing the remaining members', async () => {
    const ctx = new Context()
    onTestFinished(async () => { await ctx.fiber.dispose() })
    await ctx.plugin(SessionStore)
    const session = ctx.sessions.create(brandString<SessionId>('reentrant-batch'))
    const observed: number[] = []
    const warnings: string[] = []
    ctx.logger.warn = (warning: unknown) => { warnings.push(String(warning)) }
    ctx.on('session/event', (current, event) => {
      if (current === session && event.seq === 0) {
        session.append('request/context', { provider: 'mock', model: 'mock' })
      }
    })
    ctx.on('session/event', (current, event) => {
      if (current === session) observed.push(event.seq)
    })
    session.append([
      ['turn/start', { turn: 1 }],
      ['step/start', { turn: 1, step: 1 }],
    ])
    expect(session.seq).toBe(2)
    expect(observed).toEqual([0, 1])
    expect(warnings).toEqual([expect.stringContaining('session append cannot reenter')])
  })

  it('detaches only after every member has been observed', async () => {
    const ctx = new Context()
    onTestFinished(async () => { await ctx.fiber.dispose() })
    await ctx.plugin(SessionStore)
    const session = ctx.sessions.prepare(brandString<SessionId>('detached-append'))
    const detach = ctx.sessions.enter(session)
    ctx.sessions.announce(session)
    const observed: number[] = []
    ctx.on('session/event', (current, event) => {
      expect(ctx.sessions.get(current.id)).toBe(current)
      detach()
      observed.push(event.seq)
    })
    session.append([
      ['turn/start', { turn: 1 }],
      ['step/start', { turn: 1, step: 1 }],
    ])
    expect(observed).toEqual([0, 1])
    expect(ctx.sessions.get(session.id)).toBeUndefined()
  })

  it('folds preceding single appends before admitting an array', () => {
    const session = Session.create(brandString<SessionId>('mixed-append'))
    session.append('user/message', message('before'), { surfaceOp: 'append' })
    expect(session.surface.contentGeneration).toBe(0)
    session.append([['user/message', message('after'), { surfaceOp: 'append' }]])
    expect(session.surface.nodes).toEqual([0, 1])
    expect(session.surface.replaceGeneration).toBe(0)
  })

  it('publishes a complete group with its final surface', () => {
    const session = Session.create(brandString<SessionId>('batch'))
    const events = session.append([
      ['turn/start', { turn: 1 }],
      ['user/message', message('hello'), { surfaceOp: 'append' }],
    ])
    expect(events.map(event => event.seq)).toEqual([0, 1])
    expect(session.surface.nodes).toEqual([1])
    expect(session.deriveMessages()).toEqual([events[1]?.data])
  })

  it('retains the committed log and surface when a later candidate is invalid', () => {
    const session = Session.create(brandString<SessionId>('rejected-batch'))
    session.append('user/message', message('before'), { surfaceOp: 'append' })
    const before = session.deriveMessages()
    expect(() => session.append([
      ['user/message', message('candidate'), { surfaceOp: 'append' }],
      ['user/message', message('invalid'), { surfaceOp: { op: 'replace', startSeq: SessionSeq(40), endSeq: SessionSeq(41) } }],
    ])).toThrow()
    expect(session.seq).toBe(1)
    expect(session.deriveMessages()).toEqual(before)
    expect(session.surface.nodes).toEqual([0])
  })

  it('rolls back a veto at any position and reuses the event sequences on retry', async () => {
    const ctx = new Context()
    onTestFinished(async () => { await ctx.fiber.dispose() })
    await ctx.plugin(SessionStore)
    let index = 0
    fc.assert(fc.property(fc.nat(8), fc.nat(8), (before, after) => {
      const session = ctx.sessions.create(brandString<SessionId>(`veto-${index++}`))
      const observed: number[] = []
      const stop = ctx.on('session/event', (current, event) => {
        if (current === session) observed.push(event.seq)
      })
      const veto = new Error('veto batch member')
      const allow = ctx.on('internal/dispatch', (_mode, name, args) => {
        if (name !== 'session/event') return
        const [current, event] = args as [Session, { seq: number }]
        if (current === session && event.seq === before) throw veto
      })
      const inputs: SessionEventInput[] = [['turn/start', { turn: 1 }]]
      for (let i = 0; i < before + after; i++) {
        inputs.push(['user/message', message(String(i)), { surfaceOp: 'append' }])
      }
      try {
        const errors: unknown = expect.arrayContaining([veto])
        expect(() => session.append(inputs)).toThrow(expect.objectContaining({ errors }))
        expect(session.seq).toBe(0)
        expect(session.surface.nodes).toEqual([])
        expect(observed).toEqual([])
      } finally {
        allow()
      }
      try {
        session.append(inputs)
        expect(observed).toEqual(inputs.map((_, i) => i))
        expect(session.surface.nodes).toEqual(observed.slice(1))
      } finally {
        stop()
      }
    }), { numRuns: 16, examples: [[1, 0], [0, 0], [2, 3]] })
  })
})
