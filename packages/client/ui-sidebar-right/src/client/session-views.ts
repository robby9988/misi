/** Selection and retention policy for independently owned Sidebar Session views. */
import type { ISessions, SessionReference } from '@deepseek-ai/dsh-api-session-controller/client'
import type { SessionId } from '@deepseek-ai/dsh-session/types'
import { createSnapshotStore } from '@deepseek-ai/dsh-client-store'
import type { SidebarRetention } from '../types.ts'
import { SidebarSessionView } from './session-view.ts'

/** The reference is exclusively a framework SessionProvider target, not a business-component service. */
export interface SidebarSessionViewSnapshot {
  readonly sessionId: SessionId
  readonly reference: SessionReference
  readonly selected: boolean
  /** Stable for this View's lifetime, independently of Session injection bindings. */
  readonly retainTab: SidebarSessionView['retainTab']
}

/** Selects and retires views; the Sidebar plugin's injected dependencies own global teardown. */
export class SidebarSessionViews {
  /** Selected and retained View targets observed by the root renderer. */
  readonly source = createSnapshotStore<readonly SidebarSessionViewSnapshot[]>([])
  private readonly views = new Map<SessionId, SidebarSessionView>()
  private readonly viewsByReference = new Map<SessionReference, SidebarSessionView>()
  private selected: SessionId | undefined
  private visible = false
  private expiry: ReturnType<typeof setTimeout> | undefined
  private closed = false

  /**
   * @param sessions - allocator for each retained view's reference.
   * @param retention - limits for hidden views and background Sessions.
   */
  constructor(private readonly sessions: ISessions, private readonly retention: SidebarRetention) {}

  /**
   * Retain the selected Session and recently visited bodies until the whole Sidebar is hidden for the grace period.
   * @param sessionId - main selection, or absence.
   * @param visible - whether the selected Session shows the dock or any floating pane.
   */
  select(sessionId: SessionId | undefined, visible: boolean): void {
    if (this.closed || (this.selected === sessionId && this.visible === visible)) return
    this.selected = sessionId
    this.visible = visible
    if (visible) {
      this.cancelExpiry()
    } else if (this.retention.closedGraceMs === 0) {
      this.recycle()
      return
    } else if (this.expiry === undefined) {
      this.expiry = setTimeout(() => {
        this.expiry = undefined
        this.recycle()
      }, this.retention.closedGraceMs)
    }
    if (sessionId !== undefined) {
      const view = this.views.get(sessionId) ?? new SidebarSessionView(sessionId, this.sessions, (disposed) => {
        this.viewsByReference.delete(disposed.reference)
      }, (released) => { this.prune(released) })
      // Map order records recency independently of the stable render order.
      this.views.delete(sessionId)
      this.views.set(sessionId, view)
      this.viewsByReference.set(view.reference, view)
    }
    const retired: SidebarSessionView[] = []
    for (const view of this.views.values()) {
      if (view.sessionId !== sessionId && !view.hasRetainedTabs) retired.push(view)
    }
    const limit = this.retention.maxBackgroundSessions + Number(sessionId !== undefined)
    for (const view of retired) this.views.delete(view.sessionId)
    for (const view of this.views.values()) {
      if (this.views.size <= limit) break
      this.views.delete(view.sessionId)
      retired.push(view)
    }
    this.publish()
    for (const view of retired) view.retire()
  }

  /**
   * Bind a committed root; release retired references after that root unmounts.
   * @param reference - framework target published by this owner.
   * @returns releases this committed mount.
   */
  mount(reference: SessionReference): () => void {
    const view = this.viewsByReference.get(reference)
    if (view === undefined) {
      if (this.closed) return () => {}
      throw new Error('Sidebar Session view reference is no longer owned')
    }
    return view.mount()
  }

  /** Plugin shutdown releases every view, including any awaiting a React unmount. */
  dispose(): void {
    this.closed = true
    this.cancelExpiry()
    this.views.clear()
    this.source.set([])
    for (const view of this.viewsByReference.values()) view.dispose()
  }

  private cancelExpiry(): void {
    clearTimeout(this.expiry)
    this.expiry = undefined
  }

  private recycle(): void {
    const retired = [...this.views.values()]
    this.views.clear()
    this.source.set([])
    for (const view of retired) view.retire()
  }

  private prune(view: SidebarSessionView): void {
    if (view.sessionId === this.selected || view.hasRetainedTabs || this.views.get(view.sessionId) !== view) return
    this.views.delete(view.sessionId)
    // Render targets must be withdrawn before an unmounted view can release its reference.
    this.publish()
    view.retire()
  }

  private publish(): void {
    this.source.set([...this.views.values()].sort((a, b) => a.sessionId.localeCompare(b.sessionId)).map(view => ({
      sessionId: view.sessionId, reference: view.reference, selected: view.sessionId === this.selected, retainTab: view.retainTab,
    })))
  }
}
