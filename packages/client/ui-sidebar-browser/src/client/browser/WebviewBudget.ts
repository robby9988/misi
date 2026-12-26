/** Per-Client admission and eviction of Desktop guests across Session bindings. */

/** A mounted guest can drop its native page while keeping its tab and pending address. */
interface Guest {
  readonly visible: boolean
  attach(): void
  detach(): void
}

/** Count pending acquisitions too, so concurrent opens cannot exceed the guest limit. */
export class WebviewBudget {
  private readonly live = new Set<Guest>()
  private readonly waiting = new Set<Guest>()
  private releasing = 0

  /** @param maxLive - maximum simultaneous guest acquisitions and attached pages. */
  constructor(private readonly maxLive: number) {}

  /**
   * Reserve capacity before asking the bridge for a lease. If every guest is visible, a new
   * visible split waits until a guest hides or closes.
   * @param guest - mounted page with a navigation request.
   * @returns whether acquisition can start now.
   */
  reserve(guest: Guest): boolean {
    if (this.live.size + this.releasing >= this.maxLive) {
      const victim = [...this.live].find(page => !page.visible)
      victim?.detach()
    }
    if (this.live.size + this.releasing >= this.maxLive) {
      if (guest.visible) this.waiting.add(guest)
      else guest.detach()
      return false
    }
    this.waiting.delete(guest)
    this.live.add(guest)
    return true
  }

  /**
   * Promote revealed guests and make newly hidden capacity available to waiting panes.
   * @param guest - page whose visibility changed.
   */
  visibilityChanged(guest: Guest): void {
    if (guest.visible) {
      if (this.live.delete(guest)) this.live.add(guest)
    } else if (this.waiting.size > 0 && (this.live.has(guest) || this.waiting.has(guest))) {
      guest.detach()
    }
  }

  /**
   * Cancel a queued request or return the guest's slot to the next visible pane.
   * @param guest - page being detached, disposed or recovered from a failed acquisition.
   * @param cleanup - outstanding acquisition and lease release, when present.
   */
  release(guest: Guest, cleanup?: Promise<void>): void {
    this.waiting.delete(guest)
    if (!this.live.delete(guest)) return
    if (cleanup === undefined) {
      this.wakeNext()
      return
    }
    this.releasing++
    const finished = (): void => {
      this.releasing--
      this.wakeNext()
    }
    void cleanup.then(finished, finished)
  }

  private wakeNext(): void {
    const [next] = this.waiting
    if (next !== undefined) {
      this.waiting.delete(next)
      next.attach()
    }
  }
}
