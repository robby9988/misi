// @vitest-environment jsdom
import { afterEach, expect, it, vi } from 'vitest'
import { SlotTestRuntime } from '@deepseek-ai/dsh-client-test-runtime'
import type { SessionId } from '@deepseek-ai/dsh-session/types'
import type { TabId } from '@deepseek-ai/dsh-client-ui-dockkit/client'
import { SidebarSessionView } from '../src/client/session-view.ts'
import { SidebarSessionViews } from '../src/client/session-views.ts'
import { RETENTION_DEFAULTS } from '../src/defaults.ts'

const A = 'a' as SessionId
const B = 'b' as SessionId
const TAB = 'tab' as TabId
const runtimes: SlotTestRuntime[] = []
const owners: { dispose(): void }[] = []

afterEach(async () => {
  for (const owner of owners.splice(0)) owner.dispose()
  for (const runtime of runtimes.splice(0)) await runtime.dispose()
  vi.restoreAllMocks()
})

async function runtime() {
  const runtime = await SlotTestRuntime.create()
  runtimes.push(runtime)
  await runtime.sessions.add({ id: A })
  await runtime.sessions.add({ id: B })
  return runtime
}

it('keeps one reference per View until the final committed root of a retired View unmounts', async () => {
  const r = await runtime()
  const disposed = vi.fn()
  const changed = vi.fn()
  const view = new SidebarSessionView(A, r.sessions, disposed, changed)
  owners.push(view)
  await view.reference.ready
  const release = vi.spyOn(view.reference, 'release')
  const firstMount = view.mount()
  const secondMount = view.mount()
  const first = new AbortController()
  const second = new AbortController()
  const firstHold = view.retainTab(TAB, first.signal)
  const secondHold = view.retainTab(TAB, second.signal)
  firstHold()
  firstHold()
  expect(view.hasRetainedTabs).toBe(true)
  expect(changed).toHaveBeenCalledOnce()
  second.abort()
  secondHold()
  expect(view.hasRetainedTabs).toBe(false)
  view.retainTab(TAB, second.signal)()
  view.retire()
  firstMount()
  expect(release).not.toHaveBeenCalled()
  secondMount()
  expect(release).toHaveBeenCalledOnce()
  view.retainTab(TAB, first.signal)()
  view.dispose()
  expect(disposed).toHaveBeenCalledExactlyOnceWith(view)
})

it('retires only unselected Views without retained bodies and rejects released reference identities', async () => {
  const r = await runtime()
  const views = new SidebarSessionViews(r.sessions, RETENTION_DEFAULTS)
  owners.push(views)
  views.select(A, true)
  const first = views.source.getSnapshot()
  const a = first[0]!
  views.select(A, true)
  expect(views.source.getSnapshot()).toBe(first)
  const unmount = views.mount(a.reference)
  const lifetime = new AbortController()
  const release = vi.spyOn(a.reference, 'release')
  a.retainTab(TAB, lifetime.signal)
  views.select(B, true)
  expect(views.source.getSnapshot().map(view => [view.sessionId, view.selected])).toEqual([[A, false], [B, true]])
  lifetime.abort()
  expect(views.source.getSnapshot().map(view => view.sessionId)).toEqual([B])
  expect(release).not.toHaveBeenCalled()
  unmount()
  expect(release).toHaveBeenCalledOnce()
  expect(() => views.mount(a.reference)).toThrow('no longer owned')
  views.select(undefined, false)
  expect(views.source.getSnapshot()).toEqual([])
  views.dispose()
  views.select(A, true)
  views.mount(a.reference)()
  expect(views.source.getSnapshot()).toEqual([])
})

it('reports opening failure and releases Views even when committed roots are still present', async () => {
  const r = await runtime()
  const reference = r.sessions.retain(A, { source: 'sidebarView' })
  const failure = new Error('opening failed')
  const release = vi.fn(() => { reference.release() })
  vi.spyOn(r.sessions, 'retain').mockReturnValueOnce({
    sessionId: reference.sessionId,
    get binding() { return reference.binding },
    ready: Promise.reject(failure),
    release,
    [Symbol.dispose]: () => { reference.release() },
  })
  const error = vi.spyOn(console, 'error').mockImplementation(() => {})
  const views = new SidebarSessionViews(r.sessions, RETENTION_DEFAULTS)
  owners.push(views)
  views.select(A, true)
  const view = views.source.getSnapshot()[0]!
  const unmount = views.mount(view.reference)
  await expect(view.reference.ready).rejects.toBe(failure)
  expect(error).toHaveBeenCalledWith('Sidebar Session opening failed:', failure)
  views.dispose()
  expect(release).toHaveBeenCalledOnce()
  unmount()
  expect(release).toHaveBeenCalledOnce()
})

it('cancels the 3-minute close grace on reopen, recycles all retained views past grace, and enforces maxBackgroundSessions LRU', async () => {
  vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] })
  const r = await runtime()
  const ids = ['s1', 's2', 's3', 's4', 's5'] as SessionId[]
  for (const id of ids) await r.sessions.add({ id })

  try {
    const views = new SidebarSessionViews(r.sessions, { closedGraceMs: 180_000, maxBackgroundSessions: 3 })
    owners.push(views)

    // Visit 5 sessions with retained tabs while sidebar stays open: keeps selected + 3 most recent background = 4 total, evicting s1.
    const tabLifetimes: AbortController[] = []
    for (const id of ids) {
      views.select(id, true)
      const snap = views.source.getSnapshot().find(entry => entry.sessionId === id)!
      const abort = new AbortController()
      tabLifetimes.push(abort)
      snap.retainTab(TAB, abort.signal)
    }
    expect(views.source.getSnapshot().map(entry => entry.sessionId)).toEqual(['s2', 's3', 's4', 's5'])

    // User closes the sidebar: views stay warm for 3 minutes, and reopening within 3 minutes cancels reclamation.
    views.select('s5' as SessionId, false)
    await vi.advanceTimersByTimeAsync(120_000)
    expect(views.source.getSnapshot().length).toBe(4)
    views.select('s5' as SessionId, true)
    await vi.advanceTimersByTimeAsync(120_000)
    expect(views.source.getSnapshot().length).toBe(4)

    // User closes the sidebar and stays closed for the full 3 minutes -> all retained views recycle.
    views.select('s5' as SessionId, false)
    await vi.advanceTimersByTimeAsync(179_999)
    expect(views.source.getSnapshot().length).toBe(4)
    await vi.advanceTimersByTimeAsync(1)
    expect(views.source.getSnapshot()).toEqual([])

    // closedGraceMs = 0 recycles immediately when hidden.
    const immediate = new SidebarSessionViews(r.sessions, { closedGraceMs: 0, maxBackgroundSessions: 2 })
    owners.push(immediate)
    immediate.select(A, true)
    expect(immediate.source.getSnapshot().length).toBe(1)
    immediate.select(A, false)
    expect(immediate.source.getSnapshot()).toEqual([])
  } finally {
    vi.useRealTimers()
  }
})
