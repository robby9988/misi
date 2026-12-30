import RemoteAccess from '@deepseek-ai/dsh-api-remote-access'
/** Live tool inspection shares the real Session's unload lifetime, never its replay data. */
import { Context } from '@deepseek-ai/cordis'
import TypertRegistry from '@deepseek-ai/dsh-typert-registry'
import { expect, it, onTestFinished, vi } from 'vitest'
import type { Agent } from '@deepseek-ai/dsh-agent'
import { mountAgentLoopTestDependencies, mountAgentLoopTestHarness } from '@deepseek-ai/dsh-agent-loop-testkit'
import { brandString } from '@deepseek-ai/dsh-brand'
import type { ToolCallId } from '@deepseek-ai/dsh-llm'
import type { SessionId, SessionEvent } from '@deepseek-ai/dsh-session'
import { defineTool } from '@deepseek-ai/dsh-tools'
import type { JsonValue } from '@deepseek-ai/dsh-util-values'
import SessionToolResults, { resolveDefaultToolResultBytes, type Config } from '../src/index.ts'

async function setup(value: JsonValue = { answer: 42 }, config: Partial<Config> = {}) {
  const ctx = new Context()
  new RemoteAccess(ctx)
  onTestFinished(() => ctx.fiber.dispose())
  await mountAgentLoopTestDependencies(ctx)
  await ctx.plugin(TypertRegistry)
  const feature = ctx.plugin(SessionToolResults, config)
  await feature
  const results = ctx.get('sessionToolResults') as SessionToolResults
  ctx.effect(() => ctx.tools.register(defineTool({
    name: 'value', description: 'Return a structured value.', parameters: {},
    output: { schema: { type: 'json' }, render: () => [{ type: 'text', text: 'rendered' }] },
    execute: async () => value,
  })))
  await mountAgentLoopTestHarness(ctx)
  let agent!: Agent
  const owner = ctx.plugin({ inject: ['agentLoop'], async apply(inner: Context) {
    agent = await inner.agentLoop.create(brandString<SessionId>('live-values'))
  } })
  await owner
  const events: SessionEvent[] = []
  ctx.on('session/event', (session, event) => { if (session === agent.session) events.push(event) }, { global: true })
  let call = 0
  async function execute() {
    await ctx.tools.execute({
      agent, signal: new AbortController().signal, log: { turn: 1, step: 1 },
      calls: [{ type: 'tool-call', id: brandString<ToolCallId>(`value-call-${call++}`), name: 'value', arguments: '{}' }],
    })
    const event = events.findLast(event => event.type === 'tool/result')
    if (event === undefined) throw new Error('tool result missing')
    return event
  }
  function watch(seq: number, sessionId = agent.session.id) {
    const abort = new AbortController()
    const iterator = results.watch({ sessionId, seq }, abort.signal)[Symbol.asyncIterator]()
    onTestFinished(async () => { abort.abort(); await iterator.return?.() })
    return iterator
  }
  return { ctx, results, feature, agent, owner, execute, watch }
}

it.each([null, false, 0, '', { answer: 42 }])('retains final live value %j without adding it to the journal', async (value) => {
  const { execute, watch } = await setup(value)
  const event = await execute()
  expect(event.data).not.toHaveProperty('value')
  expect((await watch(event.seq).next()).value).toEqual({ available: true, value })
})

it('defaults to 1000 results and rejects invalid count or byte limits', () => {
  expect(SessionToolResults.Config({}).maxResultsPerSession).toBe(1000)
  expect(SessionToolResults.Config({}).maxBytesPerSession).toBeUndefined()
  expect(SessionToolResults.Config({ maxBytesPerSession: 4096 }).maxBytesPerSession).toBe(4096)
  for (const maxResultsPerSession of [0, -1, 1.5, Infinity]) {
    expect(() => SessionToolResults.Config({ maxResultsPerSession })).toThrow()
  }
  for (const maxBytesPerSession of [0, -1, 1.5, Infinity]) {
    expect(() => SessionToolResults.Config({ maxBytesPerSession })).toThrow()
  }
})

it('scales default per-Session byte budgets by memory tier and ignores malformed overrides', () => {
  const mib = 1024 ** 2
  expect(resolveDefaultToolResultBytes({ DSH_MEMORY_TIER: 'low' })).toBe(8 * mib)
  expect(resolveDefaultToolResultBytes({ DSH_MEMORY_TIER: 'balanced' })).toBe(16 * mib)
  expect(resolveDefaultToolResultBytes({ DSH_MEMORY_TIER: 'high' })).toBe(32 * mib)
  expect([8 * mib, 16 * mib, 32 * mib]).toContain(resolveDefaultToolResultBytes({ DSH_MEMORY_TIER: 'invalid' }))
})

it('evicts oldest results FIFO when retained bytes exceed maxBytesPerSession and skips oversized single entries', async () => {
  let payload: JsonValue = { text: 'a'.repeat(100) }
  const ctx = new Context()
  new RemoteAccess(ctx)
  onTestFinished(() => ctx.fiber.dispose())
  await mountAgentLoopTestDependencies(ctx)
  await ctx.plugin(TypertRegistry)
  // Each { text: 'a'.repeat(100) } estimates to ~288 bytes, so a 700-byte budget retains 2 entries.
  await ctx.plugin(SessionToolResults, { maxResultsPerSession: 100, maxBytesPerSession: 700 })
  const results = ctx.get('sessionToolResults') as SessionToolResults
  ctx.effect(() => ctx.tools.register(defineTool({
    name: 'dynamic', description: 'Return configured payload.', parameters: {},
    output: { schema: { type: 'json' }, render: () => [{ type: 'text', text: 'rendered' }] },
    execute: async () => payload,
  })))
  await mountAgentLoopTestHarness(ctx)
  let agent!: Agent
  await ctx.plugin({ inject: ['agentLoop'], async apply(inner: Context) {
    agent = await inner.agentLoop.create(brandString<SessionId>('byte-budget'))
  } })
  const events: SessionEvent[] = []
  ctx.on('session/event', (session, event) => { if (session === agent.session) events.push(event) }, { global: true })
  let call = 0
  async function run(nextPayload: JsonValue) {
    payload = nextPayload
    await ctx.tools.execute({
      agent, signal: new AbortController().signal, log: { turn: 1, step: 1 },
      calls: [{ type: 'tool-call', id: brandString<ToolCallId>(`dyn-${call++}`), name: 'dynamic', arguments: '{}' }],
    })
    return events.findLast(event => event.type === 'tool/result')!
  }
  function watch(seq: number) {
    const abort = new AbortController()
    const iterator = results.watch({ sessionId: agent.session.id, seq }, abort.signal)[Symbol.asyncIterator]()
    onTestFinished(async () => { abort.abort(); await iterator.return?.() })
    return iterator
  }

  const first = await run({ text: 'a'.repeat(100) })
  const second = await run({ text: 'b'.repeat(100) })
  const firstObserver = watch(first.seq)
  expect((await firstObserver.next()).value).toEqual({ available: true, value: { text: 'a'.repeat(100) } })

  // A third entry pushes retained bytes over 700 -> evicts the oldest entry and notifies its watcher.
  const evicted = firstObserver.next()
  const third = await run({ text: 'c'.repeat(100) })
  expect((await evicted).value).toEqual({ available: false })
  expect((await watch(second.seq).next()).value).toEqual({ available: true, value: { text: 'b'.repeat(100) } })
  expect((await watch(third.seq).next()).value).toEqual({ available: true, value: { text: 'c'.repeat(100) } })

  // A single entry larger than maxBytesPerSession is skipped without evicting existing entries.
  const oversized = await run({ huge: 'x'.repeat(1000) })
  expect((await watch(oversized.seq).next()).value).toEqual({ available: false })
  expect((await watch(second.seq).next()).value).toEqual({ available: true, value: { text: 'b'.repeat(100) } })
  expect((await watch(third.seq).next()).value).toEqual({ available: true, value: { text: 'c'.repeat(100) } })

  // Early cutoff paths for oversized arrays, many object keys, and long object keys, plus duplicate callId replacement.
  const hugeArray = await run(Array.from({ length: 200 }, (_, i) => i))
  expect((await watch(hugeArray.seq).next()).value).toEqual({ available: false })
  const manyKeysObj = Object.fromEntries(Array.from({ length: 60 }, (_, i) => [`k${i}`, i]))
  const manyKeys = await run(manyKeysObj)
  expect((await watch(manyKeys.seq).next()).value).toEqual({ available: false })
  const longKey = await run({ ['k'.repeat(400)]: 1 })
  expect((await watch(longKey.seq).next()).value).toEqual({ available: false })

  // Array and nested primitive estimation within budget works and duplicate pending callId replaces cleanly.
  const nested = await run([1, true, null, 'ok'])
  expect((await watch(nested.seq).next()).value).toEqual({ available: true, value: [1, true, null, 'ok'] })
  const dupId = brandString<ToolCallId>('dup-pending')
  payload = { v: 1 }
  await ctx.tools.execute({ agent, signal: new AbortController().signal, calls: [{ type: 'tool-call', id: dupId, name: 'dynamic', arguments: '{}' }] })
  payload = { v: 2 }
  await ctx.tools.execute({ agent, signal: new AbortController().signal, calls: [{ type: 'tool-call', id: dupId, name: 'dynamic', arguments: '{}' }] })
  const committed = agent.session.append('tool/ptc-dispatch', {
    rootCallId: dupId, parentCallId: dupId, subCallId: dupId,
    name: 'dynamic', arguments: {}, content: [{ type: 'text', text: 'rendered' }], isError: false,
  })
  expect((await watch(committed.seq).next()).value).toEqual({ available: true, value: { v: 2 } })
})

it('retains the latest 1000 results and invalidates an inspector when its result is evicted', async () => {
  const { execute, watch } = await setup()
  const first = await execute()
  const second = await execute()
  for (let i = 2; i < 1000; i++) await execute()
  const observer = watch(first.seq)
  expect((await observer.next()).value).toEqual({ available: true, value: { answer: 42 } })
  const evicted = observer.next()
  const latest = await execute()
  expect((await evicted).value).toEqual({ available: false })
  expect((await watch(first.seq).next()).value).toEqual({ available: false })
  expect((await watch(second.seq).next()).value).toEqual({ available: true, value: { answer: 42 } })
  expect((await watch(latest.seq).next()).value).toEqual({ available: true, value: { answer: 42 } })
})

it('keeps one result per Session with a limit of one, independently of other Sessions', async () => {
  const { ctx, execute, watch } = await setup(null, { maxResultsPerSession: 1 })
  const first = await execute()
  const other = await ctx.agentLoop.create(brandString<SessionId>('other-values'))
  await ctx.tools.execute({
    agent: other, signal: new AbortController().signal, log: { turn: 1, step: 1 },
    calls: [{ type: 'tool-call', id: brandString<ToolCallId>('other-call'), name: 'value', arguments: '{}' }],
  })
  expect((await watch(first.seq).next()).value).toEqual({ available: true, value: null })
  const latest = await execute()
  expect((await watch(first.seq).next()).value).toEqual({ available: false })
  expect((await watch(latest.seq).next()).value).toEqual({ available: true, value: null })
  expect((await watch(other.session.seq - 1, other.id).next()).value).toEqual({ available: true, value: null })
})

it('counts pending PTC results toward the same limit and cannot restore an evicted value on commit', async () => {
  const { ctx, agent, execute, watch } = await setup(false, { maxResultsPerSession: 2 })
  const first = await execute()
  const firstObserver = watch(first.seq)
  expect((await firstObserver.next()).value).toEqual({ available: true, value: false })
  const evicted = firstObserver.next()
  const callIds = ['pending-1', 'pending-2', 'pending-3'].map(brandString<ToolCallId>)
  for (const id of callIds) {
    await ctx.tools.execute({
      agent, signal: new AbortController().signal,
      calls: [{ type: 'tool-call', id, name: 'value', arguments: '{}' }],
    })
  }
  expect((await evicted).value).toEqual({ available: false })
  for (const [index, subCallId] of callIds.entries()) {
    const event = agent.session.append('tool/ptc-dispatch', {
      rootCallId: brandString<ToolCallId>('pending'), parentCallId: brandString<ToolCallId>('pending'), subCallId,
      name: 'value', arguments: {}, content: [{ type: 'text', text: 'rendered' }], isError: false,
    })
    expect((await watch(event.seq).next()).value).toEqual(index === 0
      ? { available: false } : { available: true, value: false })
  }
})

it('releases values on Session unload and never restores them for a same-id instance', async () => {
  const { ctx, agent, owner, execute, watch } = await setup()
  const event = await execute()
  const first = watch(event.seq)
  expect((await first.next()).value).toEqual({ available: true, value: { answer: 42 } })
  const removed = first.next()
  await owner.dispose()
  expect(ctx.sessions.get(agent.id)).toBeUndefined()
  expect((await removed).value).toEqual({ available: false })
  ctx.sessions.create(agent.id)
  expect((await watch(event.seq).next()).value).toEqual({ available: false })
})

it('observes the final post-policy value and keeps historical and failed results unavailable', async () => {
  const { ctx, execute, watch } = await setup()
  ctx.on('tools/post-execute', async () => ({ kind: 'accept', value: { replacement: true } }))
  const event = await execute()
  expect((await watch(event.seq).next()).value).toEqual({ available: true, value: { replacement: true } })
  expect((await watch(0).next()).value).toEqual({ available: false })
  ctx.on('tools/pre-execute', async () => ({ kind: 'deny', reason: 'denied' }))
  const failed = await execute()
  expect((await watch(failed.seq).next()).value).toEqual({ available: false })
})

it('pairs PTC dispatch values with their committed event sequence', async () => {
  const { ctx, agent, watch } = await setup()
  const callId = brandString<ToolCallId>('nested:ptc:1')
  await ctx.tools.execute({
    agent, signal: new AbortController().signal,
    calls: [{ type: 'tool-call', id: callId, name: 'value', arguments: '{}' }],
  })
  const event = agent.session.append('tool/ptc-dispatch', {
    rootCallId: brandString<ToolCallId>('nested'), parentCallId: brandString<ToolCallId>('nested'), subCallId: callId,
    name: 'value', arguments: {}, content: [{ type: 'text', text: 'rendered' }], isError: false,
  })
  expect(event.data).not.toHaveProperty('value')
  expect((await watch(event.seq).next()).value).toEqual({ available: true, value: { answer: 42 } })
})

it('does not let closing one inspector discard values used by another', async () => {
  const { execute, watch } = await setup()
  const event = await execute()
  const first = watch(event.seq)
  await first.next()
  await first.return?.()
  expect((await watch(event.seq).next()).value).toEqual({ available: true, value: { answer: 42 } })
})

it('publishes a committed value to concurrent observers and releases only the closed observer', async () => {
  const { ctx, agent, watch } = await setup()
  const callId = brandString<ToolCallId>('observed:ptc:1')
  await ctx.tools.execute({
    agent, signal: new AbortController().signal,
    calls: [{ type: 'tool-call', id: callId, name: 'value', arguments: '{}' }],
  })
  const seq = agent.session.seq
  const first = watch(seq)
  const second = watch(seq)
  expect((await first.next()).value).toEqual({ available: false })
  expect((await second.next()).value).toEqual({ available: false })
  await first.return?.()
  const changed = second.next()
  agent.session.append('tool/ptc-dispatch', {
    rootCallId: brandString<ToolCallId>('observed'), parentCallId: brandString<ToolCallId>('observed'), subCallId: callId,
    name: 'value', arguments: {}, content: [{ type: 'text', text: 'rendered' }], isError: false,
  })
  expect((await changed).value).toEqual({ available: true, value: { answer: 42 } })
})

it('keeps cold reads unavailable after unloading a Session with no retained results', async () => {
  const { owner, watch } = await setup()
  await owner.dispose()
  expect((await watch(0).next()).value).toEqual({ available: false })
})

it('ends active observers when the service owner is disposed', async () => {
  const { ctx, execute, watch } = await setup()
  const event = await execute()
  const observer = watch(event.seq)
  await observer.next()
  const finished = observer.next()
  await ctx.fiber.dispose()
  expect((await finished).done).toBe(true)
})

it('unloads the Trajectory service without retaining values across a remount', async () => {
  const { ctx, feature, agent, execute, watch } = await setup()
  const event = await execute()
  const observer = watch(event.seq)
  expect((await observer.next()).value).toEqual({ available: true, value: { answer: 42 } })
  const finished = observer.next()
  await feature.dispose()
  expect((await finished).done).toBe(true)
  expect(ctx.get('sessionToolResults')).toBeUndefined()
  expect(ctx.sessions.get(agent.id)).toBe(agent.session)
  const missed = await execute()
  await ctx.plugin(SessionToolResults)
  const abort = new AbortController()
  const remounted = ctx.get('sessionToolResults') as SessionToolResults
  const restored = remounted.watch({ sessionId: agent.id, seq: event.seq }, abort.signal)[Symbol.asyncIterator]()
  const absent = remounted.watch({ sessionId: agent.id, seq: missed.seq }, abort.signal)[Symbol.asyncIterator]()
  onTestFinished(async () => { abort.abort(); await restored.return?.(); await absent.return?.() })
  expect((await restored.next()).value).toEqual({ available: false })
  expect((await absent.next()).value).toEqual({ available: false })
})

it('ends a subscription whose signal was aborted before opening', async () => {
  const { results, agent } = await setup()
  const abort = new AbortController()
  abort.abort()
  const observer = results.watch({ sessionId: agent.id, seq: 0 }, abort.signal)[Symbol.asyncIterator]()
  expect((await observer.next()).done).toBe(true)
})

it('discards pending PTC values if the Session unloads before its result is committed', async () => {
  const { ctx, agent, owner, watch } = await setup()
  const callId = brandString<ToolCallId>('unloaded:ptc:1')
  await ctx.tools.execute({
    agent, signal: new AbortController().signal,
    calls: [{ type: 'tool-call', id: callId, name: 'value', arguments: '{}' }],
  })
  const observer = watch(agent.session.seq)
  expect((await observer.next()).value).toEqual({ available: false })
  const unloaded = observer.next()
  await owner.dispose()
  expect((await unloaded).value).toEqual({ available: false })
  const resumed = ctx.sessions.create(agent.id)
  const committed = resumed.append('tool/ptc-dispatch', {
    rootCallId: brandString<ToolCallId>('unloaded'), parentCallId: brandString<ToolCallId>('unloaded'), subCallId: callId,
    name: 'value', arguments: {}, content: [{ type: 'text', text: 'rendered' }], isError: false,
  })
  expect((await watch(committed.seq).next()).value).toEqual({ available: false })
})

it('checks the requested Session before returning a live result', async () => {
  const { ctx, watch, execute, agent } = await setup()
  const event = await execute()
  const allows = vi.spyOn(ctx.remoteAccess, 'allows').mockReturnValue(false)
  await expect(watch(event.seq).next()).rejects.toMatchObject({ code: 'remote-access/denied' })
  expect(allows).toHaveBeenCalledWith({ kind: 'session', id: agent.session.id })
  allows.mockReturnValue(true)
  await expect(watch(event.seq).next()).resolves.toMatchObject({ value: { available: true } })
})
