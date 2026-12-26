/** LRU eviction, visibility promotion, and waiting-pane admission for Desktop browser guests. */
import { describe, expect, it, vi } from 'vitest'
import { WebviewBudget } from '../src/client/browser/WebviewBudget.ts'

function guest(visible: boolean) {
  const g = {
    visible,
    attach: vi.fn(),
    detach: vi.fn(),
  }
  return g
}

describe('WebviewBudget', () => {
  it('evicts the least-recently-used hidden guest once maxLive is reached and promotes revealed guests', () => {
    const budget = new WebviewBudget(2)
    const a = guest(false)
    const b = guest(false)
    const c = guest(true)
    a.detach.mockImplementation(() => { budget.release(a) })
    b.detach.mockImplementation(() => { budget.release(b) })

    expect(budget.reserve(a)).toBe(true)
    expect(budget.reserve(b)).toBe(true)

    // Revealing `a` promotes it to MRU so `b` becomes the LRU victim when `c` arrives.
    a.visible = true
    budget.visibilityChanged(a)
    a.visible = false
    budget.visibilityChanged(a)

    expect(budget.reserve(c)).toBe(true)
    expect(b.detach).toHaveBeenCalledOnce()
    expect(a.detach).not.toHaveBeenCalled()

    // Revealing an untracked guest is a safe no-op.
    const untracked = guest(true)
    budget.visibilityChanged(untracked)
    budget.release(untracked)
  })

  it('queues an excess visible pane when all live guests are visible, detaches an excess hidden guest, and hands off slots on hide or release', () => {
    const budget = new WebviewBudget(2)
    const v1 = guest(true)
    const v2 = guest(true)
    const v3 = guest(true)
    const hidden = guest(false)

    v1.detach.mockImplementation(() => { budget.release(v1) })
    v3.detach.mockImplementation(() => { budget.release(v3) })

    expect(budget.reserve(v1)).toBe(true)
    expect(budget.reserve(v2)).toBe(true)

    // All live guests are visible: a hidden guest is detached immediately without waiting.
    expect(budget.reserve(hidden)).toBe(false)
    expect(hidden.detach).toHaveBeenCalledOnce()

    // A 3rd visible pane waits until an existing visible guest hides or releases.
    expect(budget.reserve(v3)).toBe(false)
    expect(v3.attach).not.toHaveBeenCalled()

    // Hiding a waiting guest detaches it and removes it from the queue.
    v3.visible = false
    budget.visibilityChanged(v3)
    expect(v3.detach).toHaveBeenCalledOnce()

    // Queue a new visible guest, then hide v1 so v1 detaches and wakes the waiting guest.
    const v4 = guest(true)
    expect(budget.reserve(v4)).toBe(false)
    v1.visible = false
    budget.visibilityChanged(v1)
    expect(v1.detach).toHaveBeenCalledOnce()
    expect(v4.attach).toHaveBeenCalledOnce()

    // Releasing v2 when nobody waits leaves everything clean.
    budget.release(v2)
  })
})
