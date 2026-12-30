/** Host Session residency: passive browsing stays cold, active chats stay warm, idle chats hibernate and resume seamlessly. */

import { mkdtempSync, realpathSync, rmSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { join } from 'node:path'
import { Context } from '@deepseek-ai/cordis'
import AgentRegistry, { type Agent, type AgentFactory, type AgentHandle } from '@deepseek-ai/dsh-agent'
import { brandString } from '@deepseek-ai/dsh-brand'
import LocalFileSystem from '@deepseek-ai/dsh-fs-local'
import SessionStore, { SESSION_FORMAT_VERSION, SessionSeq, type Session, type SessionEvent, type SessionHeader, type SessionId } from '@deepseek-ai/dsh-session'
import SessionProjectionRegistry from '@deepseek-ai/dsh-session-projection'
import { afterEach, describe, expect, it, vi } from 'vitest'
import SessionController, { resolveResidencyDefaults } from '../src/index.ts'
import type { SessionRequestId } from '../src/types.ts'
import { createSessionTestController, testSessionPersistence } from './test-remote.ts'

const contexts: Context[] = []
const tempDirs: string[] = []

afterEach(async () => {
  vi.useRealTimers()
  vi.restoreAllMocks()
  await Promise.all(contexts.splice(0).map(ctx => ctx.fiber.dispose()))
  for (const dir of tempDirs.splice(0)) rmSync(dir, { recursive: true, force: true })
})

interface StoredRecord {
  header: SessionHeader
  events: SessionEvent[]
}

function storedEvent(seq: number, text: string): SessionEvent {
  return {
    type: 'session/title',
    seq: SessionSeq(seq),
    time: 1000 + seq,
    data: { title: text, messageSeqs: [], source: { kind: 'user' } },
  }
}

interface ResidencyHarnessOptions {
  readonly stored?: Map<SessionId, StoredRecord>
  readonly idleReleaseMs?: number
  readonly maxResidentSessions?: number
  readonly residencySweepMs?: number
  readonly touchThrottleMs?: number
  readonly withPersistence?: boolean
  readonly holdDispose?: boolean
}

async function residencyHarness(options: ResidencyHarnessOptions = {}) {
  const cwd = realpathSync(mkdtempSync(join(tmpdir(), 'dsh-residency-')))
  tempDirs.push(cwd)
  const ctx = new Context()
  contexts.push(ctx)
  await ctx.plugin(SessionStore)
  await ctx.plugin(SessionProjectionRegistry)
  await ctx.plugin(AgentRegistry)
  await ctx.plugin(LocalFileSystem)

  const pendingRemoteEvents: Array<{ agentId: SessionId }> = []
  ctx.provide('typertGateway', { getPendingRemoteEvents: () => pendingRemoteEvents } as never)
  ctx.provide('workspaceRegistry', { get: () => undefined, list: () => [], archivedSessionIds: [] } as never)

  const stored = options.stored ?? new Map<SessionId, StoredRecord>()
  if (options.withPersistence !== false) {
    ctx.provide('sessionPersistence', testSessionPersistence(ctx, {
      list: async () => [...stored.values()].map(record => record.header),
      inspect: async (id) => {
        const record = stored.get(id)
        return record === undefined ? undefined : { meta: record.header, events: [...record.events] }
      },
    }) as never)
    vi.spyOn(ctx.sessions, 'flush').mockResolvedValue(true)
  }

  let disposeBarrier: PromiseWithResolvers<undefined> | undefined
  const disposedIds: SessionId[] = []

  const makeHandle = async (session: Session): Promise<AgentHandle> => {
    const agent = {
      id: session.id,
      session,
      status: 'idle' as 'idle' | 'running',
      inbox: { nextTurn: [] as unknown[], nextStep: [] as unknown[] },
      followup: vi.fn(() => {
        session.append('session/title', { title: 'prompted', messageSeqs: [], source: { kind: 'user' } })
      }),
      steer: vi.fn(),
      cancel: vi.fn(),
      ctx,
    } as never as Agent
    const detach = ctx.effect(() => ctx.sessions.enter(session))
    ctx.sessions.announce(session)
    const unregister = await ctx.agents.register(agent)
    return {
      agent,
      dispose: async () => {
        if (options.holdDispose) {
          disposeBarrier = Promise.withResolvers<undefined>()
          await disposeBarrier.promise
        }
        disposedIds.push(session.id)
        const snapshot = stored.get(session.id)
        if (snapshot !== undefined) {
          snapshot.events = [...session.snapshotEvents()]
        } else {
          stored.set(session.id, { header: { ...session.header }, events: [...session.snapshotEvents()] })
        }
        await unregister()
        await detach()
      },
    }
  }

  const factory: AgentFactory = {
    createAgent: async (_ownerCtx, { sessionId, meta }) => {
      const session = ctx.sessions.prepare(sessionId, meta === undefined ? {} : { meta })
      return makeHandle(session)
    },
    resume: async (_ownerCtx, { resumeSessionId }) => {
      const record = stored.get(resumeSessionId)
      if (record === undefined) throw new Error(`missing stored session ${resumeSessionId}`)
      const session = ctx.sessions.prepare(resumeSessionId, { meta: record.header, seed: [...record.events] })
      return makeHandle(session)
    },
  }
  ctx.agents.setFactory(factory)

  const added: Array<{ sessionId: SessionId; agentAvailable?: boolean }> = []
  const removed: SessionId[] = []
  ctx.on('api-session/added', (summary) => {
    added.push({ sessionId: summary.sessionId, agentAvailable: summary.agentAvailable })
  })
  ctx.on('api-session/removed', (sessionId) => {
    removed.push(sessionId)
  })

  const controller = await createSessionTestController(ctx, {
    defaultModelSelection: () => ({ provider: 'mock', model: 'mock' }),
    cwd,
    idleReleaseMs: options.idleReleaseMs ?? 15 * 60_000,
    ...(options.maxResidentSessions === undefined ? {} : { maxResidentSessions: options.maxResidentSessions }),
    residencySweepMs: options.residencySweepMs ?? 60_000,
    touchThrottleMs: options.touchThrottleMs ?? 30_000,
  })

  return {
    ctx,
    cwd,
    stored,
    controller,
    added,
    removed,
    disposedIds,
    pendingRemoteEvents,
    releaseDispose: () => { disposeBarrier?.resolve(undefined) },
  }
}

describe('ApiSessionResidency user-perspective lifecycle', () => {
  it('browsing 10 historical sessions with follow(activate: false) promotes zero live Agents', async () => {
    const stored = new Map<SessionId, StoredRecord>()
    const h = await residencyHarness({ stored })
    for (let i = 0; i < 10; i++) {
      const id = brandString<SessionId>(`hist-${i}`)
      stored.set(id, {
        header: { id, version: SESSION_FORMAT_VERSION, createdAt: 1000 + i, cwd: h.cwd, isSeeded: false },
        events: [storedEvent(0, `message ${i}`)],
      })
    }

    for (let i = 0; i < 10; i++) {
      const id = brandString<SessionId>(`hist-${i}`)
      const ac = new AbortController()
      const stream = h.controller.follow({ address: { kind: 'session', sessionId: id }, activate: false }, ac.signal)
      const iter = stream[Symbol.asyncIterator]()
      const first = await iter.next()
      expect(first.done).toBe(false)
      if (!first.done) expect(first.value.type).toBe('snapshot')
      ac.abort()
      await iter.return?.()
    }

    expect(h.ctx.agents.list()).toHaveLength(0)
    expect(h.ctx.sessions.list()).toHaveLength(0)
  })

  it('keeps an active conversation resident while touched, hibernates after 15 min idle without removing the row, and resumes seamlessly on next prompt', async () => {
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout', 'setInterval', 'clearInterval', 'Date'] })
    const stored = new Map<SessionId, StoredRecord>()
    const h = await residencyHarness({
      stored,
      idleReleaseMs: 15 * 60_000,
      residencySweepMs: 60_000,
      touchThrottleMs: 30_000,
    })
    const id = brandString<SessionId>('active-chat')
    stored.set(id, {
      header: { id, version: SESSION_FORMAT_VERSION, createdAt: 1000, cwd: h.cwd, isSeeded: false },
      events: [storedEvent(0, 'earlier question')],
    })

    // User sends a prompt -> promotes the cold session to a live Agent.
    await h.controller.prompt({
      sessionId: id,
      mode: 'queue',
      content: [{ type: 'text', text: 'follow-up question' }],
      requestId: brandString<SessionRequestId>('req-1'),
    }, new AbortController().signal)
    expect(h.ctx.agents.get(id)).toBeDefined()

    // Open a follow stream to verify hibernation ends it cleanly for reconnect.
    const followAbort = new AbortController()
    const followIter = h.controller.follow({ address: { kind: 'session', sessionId: id }, activate: false }, followAbort.signal)[Symbol.asyncIterator]()
    const opening = await followIter.next()
    expect(opening.done).toBe(false)

    // Foreground heartbeats every 10 minutes keep the session resident past 20 minutes.
    await vi.advanceTimersByTimeAsync(10 * 60_000)
    expect(h.controller.touch(id)).toBe(30_000)
    await vi.advanceTimersByTimeAsync(10 * 60_000)
    expect(h.ctx.agents.get(id)).toBeDefined()
    expect(h.disposedIds).toEqual([])

    // User walks away for 15 minutes -> flushed and hibernated cleanly without emitting api-session/removed.
    await vi.advanceTimersByTimeAsync(15 * 60_000)
    expect(h.ctx.agents.get(id)?.id).toBeUndefined()
    expect(h.ctx.sessions.get(id)?.id).toBeUndefined()
    expect(h.disposedIds).toEqual([id])
    expect(h.removed).toEqual([])
    expect(h.added.at(-1)).toEqual({ sessionId: id, agentAvailable: false })
    expect((await followIter.next()).done).toBe(true)

    // User comes back and sends another prompt -> resumes seamlessly from persisted log.
    await h.controller.prompt({
      sessionId: id,
      mode: 'queue',
      content: [{ type: 'text', text: 'back after break' }],
      requestId: brandString<SessionRequestId>('req-2'),
    }, new AbortController().signal)
    expect(h.ctx.agents.get(id)).toBeDefined()
    followAbort.abort()
  })

  it('keeps a resource acquired during the flush alive until its owner releases it', async () => {
    vi.useFakeTimers({ toFake: ['setInterval', 'clearInterval', 'Date'] })
    const h = await residencyHarness({ idleReleaseMs: 1_000, residencySweepMs: 1_000 })
    const { sessionId } = await h.controller.create({ cwd: h.cwd })
    const owner = h.ctx.agents.get(sessionId)
    let retained = false
    const release = h.ctx.on('agent/retain-idle', ({ agent }) => agent === owner && retained ? true : undefined)
    vi.spyOn(h.ctx.sessions, 'flush').mockImplementationOnce(async () => {
      retained = true
      return true
    })
    await vi.advanceTimersByTimeAsync(2_000)
    expect(h.disposedIds).toEqual([])
    release()
    await vi.advanceTimersByTimeAsync(1_000)
    expect(h.disposedIds).toEqual([sessionId])
  })

  it('protects busy, queued, pending-remote, workspace-active, unflushed, and mutating sessions from hibernation', async () => {
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout', 'setInterval', 'clearInterval', 'Date'] })
    const stored = new Map<SessionId, StoredRecord>()
    const h = await residencyHarness({ stored, idleReleaseMs: 5_000, residencySweepMs: 1_000 })
    const { sessionId: id } = await h.controller.create({ cwd: h.cwd })
    const agent = h.ctx.agents.get(id)!

    // 1. Running status blocks hibernation.
    ;(agent as { status: string }).status = 'running'
    await vi.advanceTimersByTimeAsync(6_000)
    expect(h.ctx.agents.get(id)?.id).toBe(id)
    ;(agent as { status: string }).status = 'idle'

    // 2. Queued inbox nextTurn / nextStep and pending remote events block hibernation.
    ;(agent.inbox.nextTurn as unknown[]).push({ id: 'q1' })
    await vi.advanceTimersByTimeAsync(2_000)
    expect(h.ctx.agents.get(id)?.id).toBe(id)
    ;(agent.inbox.nextTurn as unknown[]).length = 0
    ;(agent.inbox.nextStep as unknown[]).push({ id: 'q2' })
    await vi.advanceTimersByTimeAsync(1_000)
    expect(h.ctx.agents.get(id)?.id).toBe(id)
    ;(agent.inbox.nextStep as unknown[]).length = 0
    h.pendingRemoteEvents.push({ agentId: id })
    await vi.advanceTimersByTimeAsync(1_000)
    expect(h.ctx.agents.get(id)?.id).toBe(id)
    h.pendingRemoteEvents.length = 0

    // 3. Active workspace/session-activity waterfall blocks hibernation.
    let activeWork = true
    const stopActivity = h.ctx.on('workspace/session-activity', async ({ sessionId }, next) =>
      sessionId === id && activeWork ? [{ kind: 'turn' }] : next(),
    )
    await vi.advanceTimersByTimeAsync(2_000)
    expect(h.ctx.agents.get(id)?.id).toBe(id)
    activeWork = false
    stopActivity()

    // 4. flush returning false skips hibernation without error.
    const flushSpy = vi.spyOn(h.ctx.sessions, 'flush').mockResolvedValueOnce(false)
    await vi.advanceTimersByTimeAsync(1_000)
    expect(h.ctx.agents.get(id)?.id).toBe(id)

    // 5. Mutation during flush (session.seq advances) skips hibernation.
    flushSpy.mockImplementationOnce(async (session) => {
      session.append('session/title', { title: 'mutated during flush', messageSeqs: [], source: { kind: 'user' } })
      return true
    })
    await vi.advanceTimersByTimeAsync(1_000)
    expect(h.ctx.agents.get(id)?.id).toBe(id)

    // 6. Sweep errors are caught and logged as warnings, and subsequent sweeps still succeed.
    const warn = vi.spyOn(h.ctx.logger, 'warn')
    flushSpy.mockRejectedValueOnce(new Error('transient flush error'))
    await vi.advanceTimersByTimeAsync(1_000)
    expect(warn).toHaveBeenCalledWith(expect.stringContaining('transient flush error'))
    expect(h.ctx.agents.get(id)?.id).toBe(id)

    // 7. Once clean and idle, next sweep hibernates it.
    flushSpy.mockResolvedValue(true)
    await vi.advanceTimersByTimeAsync(1_000)
    expect(h.ctx.agents.get(id)?.id).toBeUndefined()
  })

  it('disables sweeps when idleReleaseMs is 0, ignores non-resumable or untracked sessions, and serializes concurrent resolve during hibernation', async () => {
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout', 'setInterval', 'clearInterval', 'Date'] })

    // idleReleaseMs: 0 disables automatic hibernation.
    const disabled = await residencyHarness({ idleReleaseMs: 0, residencySweepMs: 1_000 })
    const createdDisabled = await disabled.controller.create({ cwd: disabled.cwd })
    await vi.advanceTimersByTimeAsync(60_000)
    expect(disabled.ctx.agents.get(createdDisabled.sessionId)).toBeDefined()
    expect(disabled.controller.touch(brandString<SessionId>('nonexistent'))).toBe(30_000)

    // Memory-only setup (no sessionPersistence) does not track or hibernate sessions.
    const memOnly = await residencyHarness({ withPersistence: false, idleReleaseMs: 1_000, residencySweepMs: 1_000 })
    const createdMem = await memOnly.controller.create({ cwd: memOnly.cwd })
    await vi.advanceTimersByTimeAsync(5_000)
    expect(memOnly.ctx.agents.get(createdMem.sessionId)).toBeDefined()

    // Concurrent resolveAgent and create(sessionId) during in-flight hibernation each wait for release before resuming.
    const slow = await residencyHarness({ idleReleaseMs: 1_000, residencySweepMs: 1_000, holdDispose: true })
    const { sessionId: slowId } = await slow.controller.create({ cwd: slow.cwd })
    const initialAgent = slow.ctx.agents.get(slowId)!
    await vi.advanceTimersByTimeAsync(2_000)
    // Duplicate release while hibernation is already in progress declines without double-disposing.
    await slow.controller['agents'].release(slowId, initialAgent)
    const resuming = slow.controller.resolveAgent(slowId)
    slow.releaseDispose()
    const resolved = await resuming
    expect('agent' in resolved).toBe(true)

    await vi.advanceTimersByTimeAsync(2_000)
    const claiming = slow.controller.create({ sessionId: slowId, cwd: slow.cwd })
    slow.releaseDispose()
    const claimed = await claiming
    expect(claimed.sessionId).toBe(slowId)
  })

  it('arms the residency sweep timer only while resumable Agents are tracked and clears it when 0 remain', async () => {
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout', 'setInterval', 'clearInterval', 'Date'] })
    const h = await residencyHarness({ idleReleaseMs: 2_000, residencySweepMs: 1_000 })

    // 0 tracked agents at startup -> no idle sweep timer armed.
    expect(vi.getTimerCount()).toBe(0)

    const first = await h.controller.create({ cwd: h.cwd })
    expect(vi.getTimerCount()).toBe(1)

    // Tracking a second agent reuses the single sweep interval.
    const second = await h.controller.create({ cwd: h.cwd })
    expect(vi.getTimerCount()).toBe(1)

    // Keep the second agent warm while the first hibernates; timer stays armed for the second.
    await vi.advanceTimersByTimeAsync(1_500)
    h.controller.touch(second.sessionId)
    await vi.advanceTimersByTimeAsync(1_500)
    expect(h.ctx.agents.get(first.sessionId)).toBeUndefined()
    expect(h.ctx.agents.get(second.sessionId)).toBeDefined()
    expect(vi.getTimerCount()).toBe(1)

    // Once the last tracked agent hibernates, the timer disarms immediately.
    await vi.advanceTimersByTimeAsync(2_000)
    expect(h.ctx.agents.get(second.sessionId)).toBeUndefined()
    expect(vi.getTimerCount()).toBe(0)

    // Creating a new agent later re-arms the timer and hibernates cleanly.
    const third = await h.controller.create({ cwd: h.cwd })
    expect(vi.getTimerCount()).toBe(1)
    await vi.advanceTimersByTimeAsync(3_000)
    expect(h.ctx.agents.get(third.sessionId)).toBeUndefined()
    expect(vi.getTimerCount()).toBe(0)
  })

  it('resolves memory-tier residency defaults and validates maxResidentSessions and searchVisibilityCacheTtlMs', () => {
    expect(resolveResidencyDefaults({ DSH_MEMORY_TIER: 'low' })).toEqual({
      maxResidentSessions: 2,
      idleReleaseMs: 5 * 60_000,
    })
    expect(resolveResidencyDefaults({ DSH_MEMORY_TIER: 'balanced' })).toEqual({
      maxResidentSessions: 5,
      idleReleaseMs: 15 * 60_000,
    })
    expect(resolveResidencyDefaults({ DSH_MEMORY_TIER: 'high' })).toEqual({
      maxResidentSessions: 10,
      idleReleaseMs: 15 * 60_000,
    })
    const fallback = resolveResidencyDefaults({ DSH_MEMORY_TIER: 'not-a-tier' })
    expect([2, 5, 10]).toContain(fallback.maxResidentSessions)

    expect(SessionController.Config({ maxResidentSessions: 0, searchVisibilityCacheTtlMs: 0 })).toMatchObject({
      maxResidentSessions: 0,
      searchVisibilityCacheTtlMs: 0,
    })
    for (const invalid of [-1, 1.5, Number.NaN, Number.POSITIVE_INFINITY]) {
      expect(() => SessionController.Config({ maxResidentSessions: invalid })).toThrow()
      expect(() => SessionController.Config({ searchVisibilityCacheTtlMs: invalid })).toThrow()
    }
  })

  it('evicts the least-recently-used eligible idle session when maxResidentSessions is exceeded and respects touch()', async () => {
    const h = await residencyHarness({ idleReleaseMs: 0, maxResidentSessions: 2, residencySweepMs: 1_000 })
    const a = await h.controller.create({ cwd: h.cwd })
    const b = await h.controller.create({ cwd: h.cwd })
    expect(h.ctx.agents.list()).toHaveLength(2)

    // Touching A promotes it to most-recently-used, so creating C evicts B (not A).
    h.controller.touch(a.sessionId)
    const c = await h.controller.create({ cwd: h.cwd })
    await vi.waitFor(() => {
      expect(h.ctx.agents.get(b.sessionId)).toBeUndefined()
    })
    expect(h.ctx.agents.get(a.sessionId)).toBeDefined()
    expect(h.ctx.agents.get(c.sessionId)).toBeDefined()
    expect(h.removed).toEqual([])
    expect(h.disposedIds).toEqual([b.sessionId])

    // Disabling the cap with maxResidentSessions: 0 retains all sessions regardless of count.
    const uncapped = await residencyHarness({ idleReleaseMs: 0, maxResidentSessions: 0, residencySweepMs: 1_000 })
    await uncapped.controller.create({ cwd: uncapped.cwd })
    await uncapped.controller.create({ cwd: uncapped.cwd })
    await uncapped.controller.create({ cwd: uncapped.cwd })
    expect(uncapped.ctx.agents.list()).toHaveLength(3)
    expect(uncapped.disposedIds).toEqual([])
  })

  it('never evicts sessions retained by agent/retain-idle (persistent shells) even when over maxResidentSessions', async () => {
    const h = await residencyHarness({ idleReleaseMs: 0, maxResidentSessions: 2, residencySweepMs: 1_000 })
    const retainedIds = new Set<SessionId>()
    const stopRetain = h.ctx.on('agent/retain-idle', ({ agent }) => (retainedIds.has(agent.id) ? true : undefined))

    const a = await h.controller.create({ cwd: h.cwd })
    const b = await h.controller.create({ cwd: h.cwd })
    retainedIds.add(a.sessionId)
    retainedIds.add(b.sessionId)

    // C pushes count to 3 > 2, but A and B are retained (persistent shells) and C is foreground -> ZERO evictions!
    const c = await h.controller.create({ cwd: h.cwd })
    await new Promise(resolve => setTimeout(resolve, 25))
    expect(h.ctx.agents.get(a.sessionId)).toBeDefined()
    expect(h.ctx.agents.get(b.sessionId)).toBeDefined()
    expect(h.ctx.agents.get(c.sessionId)).toBeDefined()
    expect(h.disposedIds).toEqual([])

    // Creating D makes C eligible (non-foreground, not retained) -> C is evicted while A, B, and D stay alive.
    const d = await h.controller.create({ cwd: h.cwd })
    await vi.waitFor(() => {
      expect(h.ctx.agents.get(c.sessionId)).toBeUndefined()
    })
    expect(h.ctx.agents.get(a.sessionId)).toBeDefined()
    expect(h.ctx.agents.get(b.sessionId)).toBeDefined()
    expect(h.ctx.agents.get(d.sessionId)).toBeDefined()
    expect(h.disposedIds).toEqual([c.sessionId])

    // Once A releases its persistent shell, creating E evicts A (the oldest now-eligible session).
    retainedIds.delete(a.sessionId)
    const e = await h.controller.create({ cwd: h.cwd })
    await vi.waitFor(() => {
      expect(h.ctx.agents.get(a.sessionId)).toBeUndefined()
    })
    expect(h.ctx.agents.get(b.sessionId)).toBeDefined()
    expect(h.ctx.agents.get(e.sessionId)).toBeDefined()
    stopRetain()
  })

  it('reclaims excess busy sessions on a later sweep once idle and logs transient cap-eviction flush errors', async () => {
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout', 'setInterval', 'clearInterval', 'Date'] })
    const h = await residencyHarness({ idleReleaseMs: 60_000, maxResidentSessions: 1, residencySweepMs: 1_000 })
    const a = await h.controller.create({ cwd: h.cwd })
    const agentA = h.ctx.agents.get(a.sessionId)!
    ;(agentA as { status: string }).status = 'running'

    // Creating B cannot evict running A; B stays foreground.
    const b = await h.controller.create({ cwd: h.cwd })
    await vi.advanceTimersByTimeAsync(1_000)
    expect(h.ctx.agents.get(a.sessionId)).toBeDefined()
    expect(h.ctx.agents.get(b.sessionId)).toBeDefined()

    // Once A becomes idle, transient flush failure logs a warning and the next sweep evicts A to restore the cap.
    ;(agentA as { status: string }).status = 'idle'
    const warn = vi.spyOn(h.ctx.logger, 'warn')
    const flushSpy = vi.spyOn(h.ctx.sessions, 'flush').mockRejectedValueOnce(new Error('cap flush error'))
    await vi.advanceTimersByTimeAsync(1_000)
    expect(warn).toHaveBeenCalledWith(expect.stringContaining('cap flush error'))
    expect(h.ctx.agents.get(a.sessionId)).toBeDefined()

    flushSpy.mockResolvedValue(true)
    await vi.advanceTimersByTimeAsync(1_000)
    expect(h.ctx.agents.get(a.sessionId)).toBeUndefined()
    expect(h.ctx.agents.get(b.sessionId)).toBeDefined()
  })

  it('coalesces concurrent cap evictions when multiple sessions are created back to back', async () => {
    const h = await residencyHarness({ idleReleaseMs: 0, maxResidentSessions: 1, residencySweepMs: 1_000, holdDispose: true })
    const a = await h.controller.create({ cwd: h.cwd })
    const b = await h.controller.create({ cwd: h.cwd })
    // While A's disposal is held, creating C queues a follow-up eviction pass for B.
    await new Promise(resolve => setTimeout(resolve, 10))
    const c = await h.controller.create({ cwd: h.cwd })
    h.releaseDispose()
    await vi.waitFor(() => {
      expect(h.ctx.agents.get(a.sessionId)).toBeUndefined()
    })
    h.releaseDispose()
    await vi.waitFor(() => {
      expect(h.ctx.agents.get(b.sessionId)).toBeUndefined()
    })
    expect(h.ctx.agents.get(c.sessionId)).toBeDefined()
  })

  it('stops an in-flight idle sweep cleanly when the residency effect disposes mid-sweep', async () => {
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout', 'setInterval', 'clearInterval', 'Date'] })
    const h = await residencyHarness({ idleReleaseMs: 1_000, maxResidentSessions: 0, residencySweepMs: 1_000, holdDispose: true })
    await h.controller.create({ cwd: h.cwd })
    await h.controller.create({ cwd: h.cwd })
    await vi.advanceTimersByTimeAsync(2_000)
    // Dispose the context while the first session's hibernation is awaiting release; the second session is skipped.
    const disposing = h.ctx.fiber.dispose()
    h.releaseDispose()
    await disposing
    expect(h.disposedIds).toHaveLength(1)
  })
})
