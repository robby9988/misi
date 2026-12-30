/* oxlint-disable typescript/no-unsafe-assignment -- Vitest asymmetric matchers are typed as any. */

import { Context } from '@deepseek-ai/cordis'
import type { Fiber } from '@deepseek-ai/cordis'
import type {
  RemoteEventHostInfo,
  TypertRemoteEventInvocation,
  TypertRemoteEventSource,
} from '@deepseek-ai/dsh-api-gateway'
import { scopeTarget } from '@deepseek-ai/dsh-scope'
import { describe, expect, it, vi } from 'vitest'
import { apply, inject } from '../src/index.ts'

interface GatewayProbe {
  source: TypertRemoteEventSource | undefined
  host: RemoteEventHostInfo | undefined
  removals: number
  subscribers: boolean
  maxRemoteEventQueueSize: number
  hasEventSubscribers(): boolean
  registerRemoteEvents(
    source: TypertRemoteEventSource,
    host: RemoteEventHostInfo,
  ): () => Promise<void>
}

async function setup(options: { readonly maxRemoteEventQueueSize?: number } = {}): Promise<{
  readonly ctx: Context
  readonly gateway: GatewayProbe
  readonly fiber: Fiber
}> {
  const ctx = new Context()
  const gateway: GatewayProbe = {
    source: undefined,
    host: undefined,
    removals: 0,
    subscribers: true,
    maxRemoteEventQueueSize: options.maxRemoteEventQueueSize ?? 4_096,
    hasEventSubscribers: () => gateway.subscribers,
    registerRemoteEvents(source, host) {
      gateway.source = source
      gateway.host = host
      return async () => {
        if (gateway.source !== source) return
        gateway.source = undefined
        gateway.host = undefined
        gateway.removals += 1
      }
    },
  }
  ctx.reflect.provide('typertGateway', gateway)
  const fiber = ctx.plugin({ inject: [...inject], apply })
  await fiber
  return { ctx, gateway, fiber }
}

function sourceOf(gateway: GatewayProbe): TypertRemoteEventSource {
  if (gateway.source === undefined) throw new Error('fixture Gateway has no Remote event source')
  return gateway.source
}

function emitRaw(ctx: Context, event: string, args: readonly unknown[]): void {
  const emit = ctx.emit.bind(ctx) as (name: string, ...values: readonly unknown[]) => void
  emit(event, ...args)
}

function waterfallRaw(
  ctx: Context,
  target: object,
  event: string,
  args: readonly unknown[],
  next: () => Promise<unknown>,
): Promise<unknown> {
  const waterfall = ctx.waterfall.bind(ctx) as (
    receiver: object,
    name: string,
    ...values: readonly unknown[]
  ) => Promise<unknown>
  return waterfall(target, event, ...args, next)
}

function invocationOf(value: unknown): TypertRemoteEventInvocation {
  if (typeof value !== 'object' || value === null || !Object.hasOwn(value, 'context')) {
    throw new Error('fixture did not receive a scoped Remote Event invocation')
  }
  return value as TypertRemoteEventInvocation
}

describe('Remote event Host source', () => {
  it('registers the Host home used by Client connection generations', async () => {
    const { gateway, fiber } = await setup()
    expect(gateway.host?.home).toBeTypeOf('string')
    expect(gateway.host?.home.length).toBeGreaterThan(0)
    await fiber.dispose()
    expect(gateway.host).toBeUndefined()
  })

  it('gives each Client stream an independent allowlisted event queue', async () => {
    const { ctx, gateway, fiber } = await setup()
    const firstAbort = new AbortController()
    const secondAbort = new AbortController()
    const first = sourceOf(gateway)(firstAbort.signal)[Symbol.asyncIterator]()
    const second = sourceOf(gateway)(secondAbort.signal)[Symbol.asyncIterator]()

    emitRaw(ctx, 'settings/document-updated', ['ui-theme', 1])
    await expect(first.next()).resolves.toEqual({
      done: false,
      value: { event: 'settings/document-updated', args: ['ui-theme', 1] },
    })
    await expect(second.next()).resolves.toEqual({
      done: false,
      value: { event: 'settings/document-updated', args: ['ui-theme', 1] },
    })

    emitRaw(ctx, 'goal/activation-changed', [{
      sessionId: 'session-1',
      goal: { id: 'goal-1', revision: 1, activation: 'disarmed' },
    }])
    await expect(first.next()).resolves.toEqual({
      done: false,
      value: {
        event: 'goal/activation-changed',
        args: [{ sessionId: 'session-1', goal: { id: 'goal-1', revision: 1, activation: 'disarmed' } }],
      },
    })
    await expect(second.next()).resolves.toEqual({
      done: false,
      value: {
        event: 'goal/activation-changed',
        args: [{ sessionId: 'session-1', goal: { id: 'goal-1', revision: 1, activation: 'disarmed' } }],
      },
    })

    emitRaw(ctx, 'schedule/changed', [])
    await expect(first.next()).resolves.toEqual({
      done: false,
      value: { event: 'schedule/changed', args: [] },
    })
    await expect(second.next()).resolves.toEqual({
      done: false,
      value: { event: 'schedule/changed', args: [] },
    })

    emitRaw(ctx, 'web/providers-changed', [])
    await expect(first.next()).resolves.toEqual({
      done: false,
      value: { event: 'web/providers-changed', args: [] },
    })
    await expect(second.next()).resolves.toEqual({
      done: false,
      value: { event: 'web/providers-changed', args: [] },
    })

    const firstDone = first.next()
    firstAbort.abort(new Error('first Client disconnected'))
    emitRaw(ctx, 'commands/change', [])
    await expect(firstDone).resolves.toEqual({ done: true, value: undefined })
    await expect(second.next()).resolves.toEqual({
      done: false,
      value: { event: 'commands/change', args: [] },
    })

    const secondDone = second.next()
    secondAbort.abort(new Error('second Client disconnected'))
    await expect(secondDone).resolves.toEqual({ done: true, value: undefined })

    await fiber.dispose()
    expect(gateway.source).toBeUndefined()
    expect(gateway.removals).toBe(1)
    await ctx.fiber.dispose()
  })

  it('attaches each declared resource reader to its forwarded notification', async () => {
    const { ctx, gateway, fiber } = await setup()
    const abort = new AbortController()
    const stream = sourceOf(gateway)(abort.signal)[Symbol.asyncIterator]()
    const cases: readonly (readonly [string, readonly unknown[], string])[] = [
      ['api-session/activity', ['s-activity', 1], 's-activity'],
      ['api-session/added', [{ sessionId: 's-added' }], 's-added'],
      ['api-session/error', ['s-error', 'boom'], 's-error'],
      ['api-session/removed', ['s-removed'], 's-removed'],
      ['api-session/status', ['s-status', true], 's-status'],
    ]
    for (const [event, args, sessionId] of cases) {
      emitRaw(ctx, event, args)
      const next = await stream.next()
      if (next.done === true || 'context' in next.value) throw new Error(`${event} was not forwarded as a notification`)
      const frame = next.value
      expect(frame).toMatchObject({ event, args })
      expect(frame.resources?.['session']?.(...frame.args)).toBe(sessionId)
    }
    // An event that declares no resources carries no readers, so access control sees the global resource.
    emitRaw(ctx, 'commands/change', [])
    await expect(stream.next()).resolves.toEqual({ done: false, value: { event: 'commands/change', args: [] } })
    abort.abort(new Error('Client disconnected'))
    await fiber.dispose()
    await ctx.fiber.dispose()
  })

  it('rejects a non-JSON argument without poisoning the stream', async () => {
    const { ctx, gateway } = await setup()
    const abort = new AbortController()
    const iterator = sourceOf(gateway)(abort.signal)[Symbol.asyncIterator]()
    const pending = iterator.next()

    expect(() => {
      emitRaw(ctx, 'settings/document-updated', ['ui-theme', 1n])
    }).toThrow(expect.objectContaining({
      errors: expect.arrayContaining([expect.objectContaining({ message: expect.stringContaining('argument 1 is not lossless JSON data') })]),
    }))
    emitRaw(ctx, 'settings/document-updated', ['ui-theme', 2])
    await expect(pending).resolves.toEqual({
      done: false,
      value: { event: 'settings/document-updated', args: ['ui-theme', 2] },
    })

    const done = iterator.next()
    abort.abort()
    await expect(done).resolves.toEqual({ done: true, value: undefined })

    const alreadyAborted = new AbortController()
    alreadyAborted.abort()
    await expect(sourceOf(gateway)(alreadyAborted.signal)[Symbol.asyncIterator]().next())
      .resolves.toEqual({ done: true, value: undefined })
    await ctx.fiber.dispose()
  })

  it('bridges scoped waterfall result, next delegation, and rejection', async () => {
    const { ctx, gateway } = await setup()
    const abort = new AbortController()
    const iterator = sourceOf(gateway)(abort.signal)[Symbol.asyncIterator]()
    const agentCtx = ctx.extend()
    const agent = { id: 'agent-1', ctx: agentCtx }
    const target = scopeTarget(ctx, agent)
    const request = { questions: [], agent }

    await expect(async () => waterfallRaw(
      ctx,
      target,
      'user-questions/request',
      [{ questions: [], agent: { id: 'agent-2', ctx: ctx.extend() } }],
      () => Promise.resolve('host fallback'),
    )).rejects.toThrow('must carry its Agent directly')

    const claimed = waterfallRaw(
      ctx,
      target,
      'user-questions/request',
      [request],
      () => Promise.resolve('host fallback'),
    )
    const claimedDispatch = invocationOf((await iterator.next()).value)
    expect(claimedDispatch).toMatchObject({
      event: 'user-questions/request',
      request,
      context: { value: agentCtx, subject: agent, agentId: 'agent-1' },
    })
    claimedDispatch.resolve({ kind: 'result', value: 'client answer' })
    await expect(claimed).resolves.toBe('client answer')

    const delegated = waterfallRaw(
      ctx,
      target,
      'user-questions/request',
      [request],
      () => Promise.resolve('host fallback'),
    )
    const delegatedDispatch = invocationOf((await iterator.next()).value)
    delegatedDispatch.resolve({ kind: 'next' })
    await expect(delegated).resolves.toBe('host fallback')

    const rejection = Object.assign(new Error('the user cancelled ask_user_question'), {
      code: 'ASK_CANCELLED',
    })
    const rejected = waterfallRaw(
      ctx,
      target,
      'user-questions/request',
      [request],
      () => Promise.resolve('host fallback'),
    )
    const rejectedAssertion = expect(rejected).rejects.toBe(rejection)
    const rejectedDispatch = invocationOf((await iterator.next()).value)
    rejectedDispatch.reject(rejection)
    await rejectedAssertion

    const done = iterator.next()
    abort.abort()
    await expect(done).resolves.toEqual({ done: true, value: undefined })
    await ctx.fiber.dispose()
  })

  it('rejects a queued scoped waterfall when its source is withdrawn', async () => {
    const { ctx, gateway, fiber } = await setup()
    const abort = new AbortController()
    const iterator = sourceOf(gateway)(abort.signal)[Symbol.asyncIterator]()
    const delivery = iterator.next()
    const agent = { id: 'agent-1', ctx: ctx.extend() }
    const reason = new Error('forwarded event source removed')
    const pending = waterfallRaw(
      ctx,
      scopeTarget(ctx, agent),
      'user-questions/request',
      [{ questions: [], agent }],
      () => Promise.resolve('host fallback'),
    )
    const rejected = expect(pending).rejects.toBe(reason)

    abort.abort(reason)

    await rejected
    await expect(delivery).resolves.toEqual({ done: true, value: undefined })
    await fiber.dispose()
    await ctx.fiber.dispose()
  })

  it('skips JSON validation and queueing for emit events when no Client is subscribed while still forwarding waterfalls', async () => {
    const { ctx, gateway, fiber } = await setup()
    const abort = new AbortController()
    const iterator = sourceOf(gateway)(abort.signal)[Symbol.asyncIterator]()
    gateway.subscribers = false

    // Non-JSON arguments do not even enter assertJsonArgs or the queue when 0 clients subscribe.
    expect(() => { emitRaw(ctx, 'settings/document-updated', ['ui-theme', 1n]) }).not.toThrow()
    emitRaw(ctx, 'commands/change', [])

    // Scoped waterfalls still forward so a connecting owner Client can answer them.
    const agent = { id: 'agent-1', ctx: ctx.extend() }
    const pending = waterfallRaw(
      ctx,
      scopeTarget(ctx, agent),
      'user-questions/request',
      [{ questions: [], agent }],
      () => Promise.resolve('host fallback'),
    )
    const first = invocationOf((await iterator.next()).value)
    expect(first.event).toBe('user-questions/request')
    first.resolve({ kind: 'next' })
    await expect(pending).resolves.toBe('host fallback')

    // Once a subscriber connects, emit events resume forwarding and validating normally.
    gateway.subscribers = true
    emitRaw(ctx, 'commands/change', [])
    await expect(iterator.next()).resolves.toEqual({
      done: false,
      value: { event: 'commands/change', args: [] },
    })

    abort.abort()
    await fiber.dispose()
    await ctx.fiber.dispose()
  })

  it('bounds queued emit notifications to maxRemoteEventQueueSize, logs once per overflow episode, and preserves waterfalls', async () => {
    const { ctx, gateway, fiber } = await setup({ maxRemoteEventQueueSize: 2 })
    const warn = vi.spyOn(ctx.logger, 'warn').mockImplementation(() => {})
    const abort = new AbortController()
    const iterator = sourceOf(gateway)(abort.signal)[Symbol.asyncIterator]()

    emitRaw(ctx, 'settings/document-updated', ['a', 1])
    emitRaw(ctx, 'settings/document-updated', ['b', 2])
    emitRaw(ctx, 'settings/document-updated', ['c', 3])
    emitRaw(ctx, 'settings/document-updated', ['d', 4])
    expect(warn).toHaveBeenCalledTimes(1)

    // Scoped waterfalls bypass the emit cap and are never dropped.
    const agent = { id: 'agent-overflow', ctx: ctx.extend() }
    const pending = waterfallRaw(
      ctx,
      scopeTarget(ctx, agent),
      'user-questions/request',
      [{ questions: [], agent }],
      () => Promise.resolve('fallback'),
    )

    await expect(iterator.next()).resolves.toEqual({ done: false, value: { event: 'settings/document-updated', args: ['a', 1] } })
    await expect(iterator.next()).resolves.toEqual({ done: false, value: { event: 'settings/document-updated', args: ['b', 2] } })
    const wf = invocationOf((await iterator.next()).value)
    wf.resolve({ kind: 'next' })
    await expect(pending).resolves.toBe('fallback')

    // After draining below the cap, a fresh overflow episode logs a new warning.
    emitRaw(ctx, 'settings/document-updated', ['e', 5])
    emitRaw(ctx, 'settings/document-updated', ['f', 6])
    emitRaw(ctx, 'settings/document-updated', ['g', 7])
    expect(warn).toHaveBeenCalledTimes(2)

    abort.abort()
    warn.mockRestore()
    await fiber.dispose()
    await ctx.fiber.dispose()
  })
})
