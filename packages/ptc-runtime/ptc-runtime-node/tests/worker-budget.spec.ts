/** Hardware ceilings, dynamic multi-tier worker cap, standby preloading, and tiered idle reclamation for Node PTC. */
import { Duplex, PassThrough } from 'node:stream'
import { Context } from '@deepseek-ai/cordis'
import { GIB } from '@deepseek-ai/dsh-memory-profile'
import { SandboxUnavailableError } from '@deepseek-ai/dsh-sandbox'
import type { SubprocessHandle, SubprocessOutcome } from '@deepseek-ai/dsh-subprocess'
import { MAX_TIMER_DELAY_MS } from '@deepseek-ai/dsh-timeout'
import { describe, expect, it, onTestFinished, vi } from 'vitest'
import type { Config } from '../src/index.ts'
import { PROGRAM_PROTOCOL_VERSION } from '../src/protocol.ts'
import { encodePtcJsonWire } from '../src/json-wire.ts'
import { PtcWorkerTierController, resolvePtcHardwareLimits } from '../src/worker-budget.ts'
import { mountConfiguredRuntime } from './setup.ts'
import { rawPeer } from './raw-peer.ts'

interface ScriptedWorker {
  readonly handle: SubprocessHandle
  readonly terminate: ReturnType<typeof vi.fn<() => void>>
  readonly waitForExit: ReturnType<typeof vi.fn<() => Promise<boolean>>>
  readonly emit: (message: unknown) => void
  readonly completePending: (value?: number) => void
  readonly hasPendingRun: () => boolean
  readonly close: () => Promise<void>
}

interface PoolFixtureOptions {
  readonly autoComplete?: boolean
  readonly autoReady?: boolean
  readonly failWaitForExit?: Error
}

async function mountPool(config: Config, options: PoolFixtureOptions = {}) {
  const ctx = new Context()
  const workers: ScriptedWorker[] = []
  onTestFinished(async () => {
    await Promise.all(workers.map(worker => worker.close()))
  })
  const { runtime, fiber } = await mountConfiguredRuntime(ctx, config)
  vi.spyOn(ctx.subprocess, 'resolveExecutable').mockResolvedValue(process.execPath)
  const spawn = vi.spyOn(ctx.subprocess, 'spawn').mockImplementation(() => {
    const control = new Duplex({
      read() {},
      write(chunk: Buffer, _encoding, callback) {
        if (childControl.destroyed) { callback(new Error('peer closed')); return }
        childControl.push(chunk)
        callback()
      },
    })
    const childControl = new Duplex({
      read() {},
      write(chunk: Buffer, _encoding, callback) {
        if (control.destroyed) { callback(new Error('peer closed')); return }
        control.push(chunk)
        callback()
      },
    })
    const stdout = new PassThrough()
    const stderr = new PassThrough()
    const direct = Promise.withResolvers<SubprocessOutcome>()
    const writes = new Set<Promise<void>>()
    let pendingRunId: string | undefined
    const peer = rawPeer(childControl, (message) => {
      if (typeof message === 'object' && message !== null && 't' in message && message.t === 'q'
        && 'm' in message && message.m === 'run' && 'i' in message && typeof message.i === 'string') {
        pendingRunId = message.i
        if (options.autoComplete !== false) {
          emit({ t: 's', i: pendingRunId, r: { value: encodePtcJsonWire(1) } })
          pendingRunId = undefined
        }
      }
    })
    const emit = (message: unknown): void => {
      const write = peer.send(message).catch(() => {}).finally(() => { writes.delete(write) })
      writes.add(write)
    }
    const terminate = vi.fn(() => {
      stdout.end()
      stderr.end()
      direct.resolve({ exitCode: 0, signal: null })
    })
    const waitForExit = vi.fn(async () => {
      if (options.failWaitForExit !== undefined) throw options.failWaitForExit
      return true
    })
    const handle: SubprocessHandle = {
      stdin: undefined,
      stdout,
      stderr,
      control,
      collected: {},
      done: direct.promise,
      terminate,
      waitForExit,
    }
    const worker: ScriptedWorker = {
      handle,
      terminate,
      waitForExit,
      emit,
      completePending(value = 1) {
        if (pendingRunId === undefined) return
        const id = pendingRunId
        pendingRunId = undefined
        emit({ t: 's', i: id, r: { value: encodePtcJsonWire(value) } })
      },
      hasPendingRun: () => pendingRunId !== undefined,
      async close() {
        peer.close()
        control.destroy()
        stdout.destroy()
        stderr.destroy()
        direct.resolve({ exitCode: 0, signal: null })
        await Promise.all(writes)
      },
    }
    workers.push(worker)
    if (options.autoReady !== false) {
      queueMicrotask(() => { emit({ t: 'q', m: 'ready', a: [PROGRAM_PROTOCOL_VERSION] }) })
    }
    return handle
  })
  return { ctx, runtime, fiber, spawn, workers }
}

describe('resolvePtcHardwareLimits', () => {
  it('derives hardware-bounded defaults for 8 GiB, 16 GiB, and 32 GiB machines', () => {
    const low = resolvePtcHardwareLimits({}, {}, { totalMemoryBytes: 8 * GIB, availableParallelism: 8 })
    expect(low).toMatchObject({ baseMaxWorkers: 1, hardMaxWorkers: 2, defaultWorkerHeapMb: 256, profile: { tier: 'low' } })

    const balanced = resolvePtcHardwareLimits({}, {}, { totalMemoryBytes: 16 * GIB, availableParallelism: 8 })
    expect(balanced).toMatchObject({ baseMaxWorkers: 2, hardMaxWorkers: 4, defaultWorkerHeapMb: 512, profile: { tier: 'balanced' } })

    const high = resolvePtcHardwareLimits({}, {}, { totalMemoryBytes: 32 * GIB, availableParallelism: 16 })
    expect(high).toMatchObject({ baseMaxWorkers: 2, hardMaxWorkers: 8, defaultWorkerHeapMb: 1024, profile: { tier: 'high' } })
  })

  it('always clamps explicit maxWorkers and initialMaxWorkers to the hardware ceiling', () => {
    const clamped = resolvePtcHardwareLimits(
      { initialMaxWorkers: 10, maxWorkers: 99 },
      {},
      { totalMemoryBytes: 8 * GIB, availableParallelism: 8 },
    )
    expect(clamped.hardMaxWorkers).toBe(2)
    expect(clamped.baseMaxWorkers).toBe(2)
  })

  it('honors config.memoryTier over env and ignores malformed DSH_MEMORY_TIER', () => {
    const fromEnv = resolvePtcHardwareLimits({}, { DSH_MEMORY_TIER: 'low' }, { totalMemoryBytes: 32 * GIB, availableParallelism: 16 })
    expect(fromEnv.profile.tier).toBe('low')
    expect(fromEnv.hardMaxWorkers).toBe(2)

    const fromConfig = resolvePtcHardwareLimits({ memoryTier: 'balanced' }, { DSH_MEMORY_TIER: 'low' }, { totalMemoryBytes: 32 * GIB, availableParallelism: 16 })
    expect(fromConfig.profile.tier).toBe('balanced')

    const malformed = resolvePtcHardwareLimits({}, { DSH_MEMORY_TIER: 'invalid-tier' }, { totalMemoryBytes: 32 * GIB, availableParallelism: 16 })
    expect(malformed.profile.tier).toBe('high')
  })

  it('reads defaults from the live host when env and host arguments are omitted', () => {
    const limits = resolvePtcHardwareLimits({})
    expect(limits.hardMaxWorkers).toBeGreaterThanOrEqual(1)
    expect(limits.baseMaxWorkers).toBeLessThanOrEqual(limits.hardMaxWorkers)
  })
})

describe('PtcWorkerTierController', () => {
  it('steps up one tier after repeated pressure inside the sliding window and never exceeds hardMaxWorkers', () => {
    const controller = new PtcWorkerTierController(1, 3, 2, 1000)
    expect(controller.currentCap).toBe(1)
    expect(controller.recordPressure(100)).toBe(false)
    // Prior event expired outside the 1000ms window.
    expect(controller.recordPressure(1200)).toBe(false)
    expect(controller.currentCap).toBe(1)
    expect(controller.recordPressure(1500)).toBe(true)
    expect(controller.currentCap).toBe(2)
    expect(controller.recordPressure(1600)).toBe(false)
    expect(controller.recordPressure(1700)).toBe(true)
    expect(controller.currentCap).toBe(3)
    // Hard ceiling blocks further escalation.
    expect(controller.recordPressure(1800)).toBe(false)
    expect(controller.recordPressure(1900)).toBe(false)
    expect(controller.currentCap).toBe(3)
  })

  it('steps back down when underutilized and selects faster idle reclamation above the base tier', () => {
    const controller = new PtcWorkerTierController(1, 3, 1, 1000)
    expect(controller.idleTimeoutFor(1, 0, 50)).toBe(0)
    expect(controller.idleTimeoutFor(1, 300, 50)).toBe(300)
    controller.recordPressure(10)
    controller.recordPressure(20)
    expect(controller.currentCap).toBe(3)
    expect(controller.idleTimeoutFor(2, 300, 50)).toBe(50)
    expect(controller.idleTimeoutFor(2, 30, 50)).toBe(30)
    controller.stepDownIfUnderutilized(3)
    expect(controller.currentCap).toBe(3)
    controller.stepDownIfUnderutilized(2)
    expect(controller.currentCap).toBe(2)
    controller.stepDownIfUnderutilized(0)
    expect(controller.currentCap).toBe(1)
    controller.stepDownIfUnderutilized(0)
    expect(controller.currentCap).toBe(1)
  })
})

describe('NodePtcRuntime config validation for worker-budget options', () => {
  it.each([
    [{ initialMaxWorkers: 0 }, 'initialMaxWorkers must be a positive integer'],
    [{ initialMaxWorkers: 1.5 }, 'initialMaxWorkers must be a positive integer'],
    [{ maxWorkers: -1 }, 'maxWorkers must be a positive integer'],
    [{ idleTimeoutMs: -1 }, 'idleTimeoutMs must be non-negative and finite'],
    [{ idleTimeoutMs: Number.NaN }, 'idleTimeoutMs must be non-negative and finite'],
    [{ elevatedIdleTimeoutMs: 0 }, 'elevatedIdleTimeoutMs must be positive and finite'],
    [{ escalationWindowMs: MAX_TIMER_DELAY_MS + 1 }, 'escalationWindowMs exceeds the supported timer range'],
    [{ idleTimeoutMs: MAX_TIMER_DELAY_MS + 1 }, 'idleTimeoutMs exceeds the supported timer range'],
    [{ elevatedIdleTimeoutMs: MAX_TIMER_DELAY_MS + 1 }, 'elevatedIdleTimeoutMs exceeds the supported timer range'],
    [{ escalationThreshold: 1.5 }, 'escalationThreshold must be an integer'],
    [{ escalationWindowMs: 1.5 }, 'escalationWindowMs must be an integer'],
    [{ idleTimeoutMs: 1.5 }, 'idleTimeoutMs must be an integer'],
    [{ elevatedIdleTimeoutMs: 1.5 }, 'elevatedIdleTimeoutMs must be an integer'],
  ] as const)('rejects invalid worker-budget config %j', async (bad, message) => {
    const ctx = new Context()
    onTestFinished(async () => { await ctx.fiber.dispose() })
    await expect(mountConfiguredRuntime(ctx, bad as Config)).rejects.toThrow(message)
  })
})

describe('NodePtcRuntime user-perspective worker pool', () => {
  it.each([false, true])('admits one concurrent request for the last slot, including eviction (occupied: %s)', async (occupied) => {
    const h = await mountPool({ initialMaxWorkers: 1, maxWorkers: 1, idleTimeoutMs: 0 })
    const run = () => h.runtime.run(h.runtime.resolve({ program: '1', bindings: [], stateOwner: {} }))
    if (occupied) await run()
    const results = await Promise.allSettled([run(), run()])
    expect(results).toMatchObject([
      { status: 'fulfilled', value: { value: 1 } },
      { status: 'rejected', reason: { code: 'PTC_RUNTIME_UNAVAILABLE' } },
    ])
    expect(h.spawn).toHaveBeenCalledTimes(occupied ? 2 : 1)
  })

  it('rejects concurrent first calls for the same owner before starting a second process', async () => {
    const h = await mountPool({ initialMaxWorkers: 2, maxWorkers: 2, idleTimeoutMs: 0 })
    const spec = h.runtime.resolve({ program: '1', bindings: [], stateOwner: {} })
    const results = await Promise.allSettled([h.runtime.run(spec), h.runtime.run(spec)])
    expect(results[1]).toMatchObject({ status: 'rejected', reason: { code: 'PTC_RUNTIME_CONFLICT' } })
    expect(h.spawn).toHaveBeenCalledOnce()
  })

  it('leaves retained state intact when an already cancelled call reaches a full pool', async () => {
    const h = await mountPool({ maxWorkers: 1, idleTimeoutMs: 0 })
    const spec = h.runtime.resolve({ program: '1', bindings: [], stateOwner: {} })
    await h.runtime.run(spec)
    for (const options of [{ stateOwner: {} }, {}]) {
      const result = await h.runtime.run(h.runtime.resolve({ program: '1', bindings: [], ...options, signal: AbortSignal.abort('cancelled') }))
      expect(result.error?.kind).toBe('abort')
    }
    await h.runtime.run(spec)
    expect(h.spawn).toHaveBeenCalledOnce()
  })

  it('starts the idle timer only after a run that claimed a warming process finishes', async () => {
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout', 'Date'] })
    onTestFinished(() => { vi.useRealTimers() })
    const h = await mountPool({ maxWorkers: 1, idleTimeoutMs: 100 }, { autoReady: false, autoComplete: false })
    const preload = h.runtime.preload()
    await expect.poll(() => h.workers.length).toBe(1)
    const worker = h.workers[0] as ScriptedWorker
    const running = h.runtime.run(h.runtime.resolve({ program: '1', bindings: [], stateOwner: {} }))
    await vi.advanceTimersByTimeAsync(0)
    worker.emit({ t: 'q', m: 'ready', a: [PROGRAM_PROTOCOL_VERSION] })
    await preload
    await expect.poll(worker.hasPendingRun).toBe(true)
    await vi.advanceTimersByTimeAsync(100)
    worker.completePending()
    expect((await running).error).toBeUndefined()
    expect(worker.terminate).not.toHaveBeenCalled()
    await vi.advanceTimersByTimeAsync(100)
    expect(worker.terminate).toHaveBeenCalledOnce()
  })

  it('preloads a standby worker, reuses it on a matching owner run, and skips incompatible or over-cap claims', async () => {
    const h = await mountPool({ memoryTier: 'high', initialMaxWorkers: 2, maxWorkers: 2, idleTimeoutMs: 0 })
    const policy = h.ctx.sandboxPolicy.resolve()
    await expect(h.runtime.preload({ cwd: 'relative/path' })).rejects.toThrow('absolute cwd')

    await h.runtime.preload()
    expect(h.spawn).toHaveBeenCalledTimes(1)
    // Repeated preload reuses the live standby worker.
    await h.runtime.preload()
    expect(h.spawn).toHaveBeenCalledTimes(1)

    // A temporary one-shot call in persistent mode must not steal a retained standby worker.
    await h.runtime.run(h.runtime.resolve({ program: '1', bindings: [] }))
    expect(h.spawn).toHaveBeenCalledTimes(2)

    // Mismatched sandbox policy (mode, workspaceRoot, sessionId, additionalWritableRoots) does not claim standby.
    const ownerOther = {}
    await h.runtime.run(h.runtime.resolve({
      program: '1', bindings: [], stateOwner: ownerOther,
      sandboxPolicy: { ...policy, additionalWritableRoots: ['/extra'] },
    }))
    expect(h.spawn).toHaveBeenCalledTimes(3)
    // Pool is now at currentCap (2: standby + ownerOther), so another preload is a no-op.
    await h.runtime.preload()
    expect(h.spawn).toHaveBeenCalledTimes(3)

    // Matching owner claims the preloaded standby with zero additional spawn.
    const ownerMatch = {}
    await h.runtime.run(h.runtime.resolve({ program: '1', bindings: [], stateOwner: ownerMatch, sandboxPolicy: policy }))
    expect(h.spawn).toHaveBeenCalledTimes(3)

    // With standby consumed and pool full (2 retained owners at currentCap=2), preload is a no-op.
    await h.runtime.preload()
    expect(h.spawn).toHaveBeenCalledTimes(3)

    // Preload also works in per-call mode where runs have no stateOwner.
    const perCall = await mountPool({ executionMode: 'per-call', memoryTier: 'high', initialMaxWorkers: 2, maxWorkers: 2, idleTimeoutMs: 0 })
    await perCall.runtime.preload()
    expect(perCall.spawn).toHaveBeenCalledTimes(1)
    await perCall.runtime.run(perCall.runtime.resolve({ program: 'return 1', bindings: [] }))
    expect(perCall.spawn).toHaveBeenCalledTimes(1)

    // Preload rejects after runtime disposal.
    await h.fiber.dispose()
    await expect(h.runtime.preload()).rejects.toThrow('preload after disposal')
  })

  it('compares sandbox additionalWritableRoots element-by-element and skips mismatched mode/root/session standby', async () => {
    const h = await mountPool({ memoryTier: 'high', initialMaxWorkers: 3, maxWorkers: 3, idleTimeoutMs: 0 })
    const base = h.ctx.sandboxPolicy.resolve()
    const withRoots = { ...base, additionalWritableRoots: ['/a', '/b'] }
    await h.runtime.preload({ sandboxPolicy: withRoots, cwd: base.workspaceRoot })
    expect(h.spawn).toHaveBeenCalledTimes(1)

    // Different mode does not claim standby.
    await h.runtime.run(h.runtime.resolve({
      program: '1', bindings: [], stateOwner: {},
      sandboxPolicy: { ...withRoots, mode: 'read-only' },
    }))
    expect(h.spawn).toHaveBeenCalledTimes(2)

    // Same root length but different root element does not claim standby.
    await h.runtime.run(h.runtime.resolve({
      program: '1', bindings: [], stateOwner: {},
      sandboxPolicy: { ...base, additionalWritableRoots: ['/a', '/c'] },
    }))
    expect(h.spawn).toHaveBeenCalledTimes(3)

    // Exact matching roots claims the standby without spawning a 4th worker.
    await h.runtime.run(h.runtime.resolve({
      program: '1', bindings: [], stateOwner: {},
      sandboxPolicy: { ...base, additionalWritableRoots: ['/a', '/b'] },
    }))
    expect(h.spawn).toHaveBeenCalledTimes(3)
  })

  it('evicts standby before idle owners, steps up tier under repeated pressure, and enforces the hardware ceiling', async () => {
    const h = await mountPool(
      { memoryTier: 'balanced', initialMaxWorkers: 1, maxWorkers: 2, escalationThreshold: 2, escalationWindowMs: 60_000, idleTimeoutMs: 0 },
      { autoComplete: false },
    )
    expect(h.runtime.currentWorkerCap).toBe(1)

    // Preload a standby worker, then run a non-matching owner -> pressure #1 (cap stays 1), standby is evicted first.
    await h.runtime.preload({ sandboxPolicy: { ...h.ctx.sandboxPolicy.resolve(), mode: 'read-only' } })
    expect(h.spawn).toHaveBeenCalledTimes(1)
    const ownerA = {}
    const runA = h.runtime.run(h.runtime.resolve({ program: '1', bindings: [], stateOwner: ownerA }))
    await expect.poll(() => h.workers[1]?.hasPendingRun()).toBe(true)
    expect(h.workers[0]!.terminate).toHaveBeenCalledOnce()
    expect(h.runtime.currentWorkerCap).toBe(1)

    // While ownerA is actively running at cap=1, ownerB hits pressure #2 -> cap escalates to 2 and runs concurrently.
    const ownerB = {}
    const runB = h.runtime.run(h.runtime.resolve({ program: '1', bindings: [], stateOwner: ownerB }))
    await expect.poll(() => h.workers[2]?.hasPendingRun()).toBe(true)
    expect(h.runtime.currentWorkerCap).toBe(2)

    // Both workers are busy at the hardware ceiling (2): a 3rd retained owner AND a temporary call are both rejected.
    await expect(h.runtime.run(h.runtime.resolve({ program: '1', bindings: [], stateOwner: {} })))
      .rejects.toMatchObject({ code: 'PTC_RUNTIME_UNAVAILABLE' })
    await expect(h.runtime.run(h.runtime.resolve({ program: '1', bindings: [] })))
      .rejects.toMatchObject({ code: 'PTC_RUNTIME_UNAVAILABLE' })

    // Complete A and B so both become idle; a 3rd owner now evicts the oldest idle worker (A).
    h.workers[1]!.completePending(10)
    await runA
    h.workers[2]!.completePending(20)
    await runB
    const ownerC = {}
    const runC = h.runtime.run(h.runtime.resolve({ program: '1', bindings: [], stateOwner: ownerC }))
    await expect.poll(() => h.workers[3]?.hasPendingRun()).toBe(true)
    expect(h.workers[1]!.terminate).toHaveBeenCalledOnce()
    expect(h.workers[2]!.terminate).not.toHaveBeenCalled()
    h.workers[3]!.completePending(30)
    await runC
  })

  it('reclaims elevated workers faster when idle and steps the cap back down to the base tier', async () => {
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout', 'Date'] })
    onTestFinished(() => { vi.useRealTimers() })

    const h = await mountPool({
      memoryTier: 'balanced',
      initialMaxWorkers: 1,
      maxWorkers: 2,
      escalationThreshold: 1,
      escalationWindowMs: 60_000,
      idleTimeoutMs: 1_000,
      elevatedIdleTimeoutMs: 100,
    })

    const ownerA = {}
    const ownerB = {}
    await h.runtime.run(h.runtime.resolve({ program: '1', bindings: [], stateOwner: ownerA }))
    await h.runtime.run(h.runtime.resolve({ program: '1', bindings: [], stateOwner: ownerB }))
    expect(h.runtime.currentWorkerCap).toBe(2)
    expect(h.spawn).toHaveBeenCalledTimes(2)

    // ownerB completed at elevated occupancy (2 > base 1), so its idle timer is 100ms.
    await vi.advanceTimersByTimeAsync(100)
    await expect.poll(() => h.workers[1]!.terminate).toHaveBeenCalledOnce()
    expect(h.runtime.currentWorkerCap).toBe(1)

    // Reusing ownerA before its 1000ms timer resets its idle timer without spawning a new process.
    await vi.advanceTimersByTimeAsync(500)
    expect(h.workers[0]!.terminate).not.toHaveBeenCalled()
    await h.runtime.run(h.runtime.resolve({ program: '1', bindings: [], stateOwner: ownerA }))
    expect(h.spawn).toHaveBeenCalledTimes(2)

    // After 1000ms of inactivity, ownerA is reclaimed too.
    await vi.advanceTimersByTimeAsync(1_000)
    await expect.poll(() => h.workers[0]!.terminate).toHaveBeenCalledOnce()

    // If a worker exits asynchronously while its idle timer is armed, firing the timer is a safe no-op.
    const ownerC = {}
    await h.runtime.run(h.runtime.resolve({ program: '1', bindings: [], stateOwner: ownerC }))
    h.workers[2]!.terminate()
    await expect.poll(() => h.workers[2]!.terminate).toHaveBeenCalledTimes(2)
    await vi.advanceTimersByTimeAsync(1_000)
    expect(h.workers[2]!.terminate).toHaveBeenCalledTimes(2)
  })

  it.each(['complete', 'fail', 'release', 'abort', 'dispose'])('joins idle eviction before reusing the same owner (%s)', async (action) => {
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout', 'Date'] })
    onTestFinished(() => { vi.useRealTimers() })
    const h = await mountPool({ maxWorkers: 1, idleTimeoutMs: 50 })
    const owner = {}
    const run = (options: { signal?: AbortSignal } = {}) => h.runtime.run(h.runtime.resolve({
      program: '1', bindings: [], stateOwner: owner, ...options,
    }))
    await run()
    const worker = h.workers[0]!
    const stopped = Promise.withResolvers<boolean>()
    worker.waitForExit.mockReturnValueOnce(stopped.promise)
    try {
      await vi.advanceTimersByTimeAsync(50)
      expect(worker.waitForExit).toHaveBeenCalledOnce()
      const controller = new AbortController()
      const result = Promise.allSettled([run({ signal: controller.signal })])
      await vi.advanceTimersByTimeAsync(0)
      await expect(run()).rejects.toMatchObject({ code: 'PTC_RUNTIME_CONFLICT' })
      expect(h.spawn).toHaveBeenCalledOnce()
      if (action === 'complete') {
        stopped.resolve(true)
        await expect(result).resolves.toMatchObject([{ status: 'fulfilled', value: { value: 1 } }])
        expect(worker.waitForExit).toHaveBeenCalledOnce()
        expect(h.spawn).toHaveBeenCalledTimes(2)
        return
      }
      if (action === 'fail') {
        stopped.reject(new Error('lost process observation'))
        await expect(result).resolves.toMatchObject([{ status: 'rejected', reason: { code: 'PTC_RUNTIME_UNAVAILABLE' } }])
        await expect(run()).rejects.toMatchObject({ code: 'PTC_RUNTIME_UNAVAILABLE' })
        expect(worker.waitForExit).toHaveBeenCalledOnce()
        await h.runtime.release(owner)
        expect(worker.waitForExit).toHaveBeenCalledTimes(2)
      } else {
        let closing: Promise<void> | undefined
        if (action === 'release') closing = h.runtime.release(owner)
        else if (action === 'dispose') closing = h.fiber.dispose()
        else controller.abort()
        stopped.resolve(true)
        await closing
        await expect(result).resolves.toMatchObject([{ status: 'fulfilled', value: { error: { kind: 'abort' } } }])
        expect(worker.waitForExit).toHaveBeenCalledOnce()
      }
      expect(h.spawn).toHaveBeenCalledOnce()
      if (action === 'dispose') return
      await expect(run()).resolves.toMatchObject({ value: 1 })
      expect(h.spawn).toHaveBeenCalledTimes(2)
    } finally {
      stopped.resolve(true)
    }
  })

  it('logs a warning if idle eviction fails and removes a standby worker that fails during warmup', async () => {
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout', 'Date'] })
    onTestFinished(() => { vi.useRealTimers() })

    const h = await mountPool(
      { memoryTier: 'balanced', initialMaxWorkers: 1, maxWorkers: 2, idleTimeoutMs: 50, elevatedIdleTimeoutMs: 50 },
      { failWaitForExit: new Error('stuck child') },
    )
    const warn = vi.spyOn(h.ctx.logger, 'warn')
    await h.runtime.run(h.runtime.resolve({ program: '1', bindings: [], stateOwner: {} }))
    await vi.advanceTimersByTimeAsync(50)
    await expect.poll(() => warn).toHaveBeenCalledWith(expect.stringContaining('idle worker eviction failed'))
    // Allow disposal to succeed cleanly during teardown.
    h.workers[0]!.waitForExit.mockResolvedValue(true)

    const hFail = await mountPool(
      { memoryTier: 'balanced', initialMaxWorkers: 1, maxWorkers: 2, idleTimeoutMs: 0 },
      { autoReady: false },
    )
    vi.spyOn(hFail.ctx.subprocess, 'resolveExecutable').mockRejectedValueOnce(new SandboxUnavailableError('read-only'))
    await hFail.runtime.preload()
    expect(hFail.spawn).not.toHaveBeenCalled()

    // Non-sandbox startup failure during warmup also cleans up the standby worker.
    vi.spyOn(hFail.ctx.subprocess, 'resolveExecutable').mockRejectedValueOnce(new Error('exec failed'))
    await hFail.runtime.preload()
    expect(hFail.spawn).not.toHaveBeenCalled()

    // A worker that exits while starting cleanly completes warmup without leaving a broken standby.
    vi.spyOn(hFail.ctx.subprocess, 'resolveExecutable').mockResolvedValue(process.execPath)
    const preloading = hFail.runtime.preload()
    await expect.poll(() => hFail.workers.length).toBe(1)
    hFail.workers[0]!.emit({ t: 'q', m: 'ready', a: [PROGRAM_PROTOCOL_VERSION + 1] })
    await preloading
    // Next preload spawns a fresh standby because the broken one was removed.
    const second = hFail.runtime.preload()
    await expect.poll(() => hFail.workers.length).toBe(2)
    hFail.workers[1]!.emit({ t: 'q', m: 'ready', a: [PROGRAM_PROTOCOL_VERSION] })
    await second
  })
})
