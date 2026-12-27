/**
 * Framework-free boot page and failure report. It remains available when a
 * client plugin fails because React arrives only with the UI renderer.
 * @module @deepseek-ai/dsh-client-web/src/boot-page
 */
import type { LoaderEntryState } from './loader-status.ts'
import css from './boot-page.module.css'

const SVG_NS = 'http://www.w3.org/2000/svg'
const MISI_MS_MARK_PATH =
  'M 84 82 V 20 Q 84 16 80 18 L 53 33 Q 50 35 47 33 L 20 18 Q 16 16 16 20 V 78 Q 16 84 22 84'
  + ' H 59 C 71 84 71 67 59 67 H 41 C 29 67 29 50 41 50 H 68'

type BootPhase = 'connecting' | 'loading' | 'ready'

interface BootMessages {
  readonly connecting: string
  readonly loading: string
  readonly ready: string
  readonly failed: string
}

const BOOT_MESSAGES: Readonly<Record<'en' | 'zh', BootMessages>> = {
  en: {
    connecting: 'Starting workbench…',
    loading: 'Loading plugins…',
    ready: 'Workbench ready',
    failed: 'Failed to load plugins',
  },
  zh: {
    connecting: '正在启动工作台…',
    loading: '正在加载插件…',
    ready: '工作台已就绪',
    failed: '插件加载失败',
  },
}

/** Pick Chinese or English boot copy before client-locale loads. */
function resolveBootMessages(doc: Document): BootMessages {
  const docLang = doc.documentElement.lang.trim().toLowerCase()
  const lang = docLang === '' || docLang === 'en' ? navigator.language.toLowerCase() : docLang
  return lang.startsWith('zh') ? BOOT_MESSAGES.zh : BOOT_MESSAGES.en
}

/** Create a div with one module class and optional text. */
function div(doc: Document, className: string | undefined, text?: string): HTMLDivElement {
  const el = doc.createElement('div')
  el.className = className ?? ''
  if (text !== undefined) el.textContent = text
  return el
}

/** Create an SVG element with attributes in the SVG namespace. */
function svgEl<K extends keyof SVGElementTagNameMap>(
  doc: Document,
  tag: K,
  attrs: Readonly<Record<string, string>>,
): SVGElementTagNameMap[K] {
  const el = doc.createElementNS(SVG_NS, tag)
  for (const [name, value] of Object.entries(attrs)) el.setAttribute(name, value)
  return el
}

/** Build the Misi one-stroke M·S progress emblem without framework dependencies. */
function createBrandMark(doc: Document): HTMLDivElement {
  const host = div(doc, css.mark)
  host.dataset.dshBootSpinner = ''
  const svg = svgEl(doc, 'svg', {
    class: css.svg ?? '',
    viewBox: '0 0 100 100',
    width: '48',
    height: '48',
    fill: 'none',
    'aria-hidden': 'true',
  })
  const track = svgEl(doc, 'path', {
    class: css.track ?? '',
    d: MISI_MS_MARK_PATH,
    pathLength: '100',
  })
  const stroke = svgEl(doc, 'path', {
    class: css.stroke ?? '',
    d: MISI_MS_MARK_PATH,
    pathLength: '100',
  })
  const spark = svgEl(doc, 'circle', {
    class: css.spark ?? '',
    cx: '50',
    cy: '17',
    r: '5.8',
  })
  svg.append(track, stroke, spark)
  host.append(svg)
  return host
}

/** Kernel-owned page mounted below the application's root element. */
export class BootPage {
  private readonly doc: Document
  private readonly messages: BootMessages
  private readonly root: HTMLDivElement
  private readonly card: HTMLDivElement
  private readonly mark: HTMLDivElement
  private readonly wordmark: HTMLDivElement
  private readonly progressTrack: HTMLDivElement
  private readonly progressFill: HTMLDivElement
  private readonly hint: HTMLDivElement
  private readonly counter: HTMLDivElement
  private readonly states = new Map<string, LoaderEntryState>()
  private readonly active = new Set<string>()
  private phase: BootPhase = 'connecting'
  private total = 0
  private failure: string | undefined

  /**
   * Build and attach the boot page.
   * @param container - Application mount point.
   */
  constructor(private readonly container: HTMLElement) {
    this.doc = container.ownerDocument
    this.messages = resolveBootMessages(this.doc)
    // UiRenderer hydrates `:scope > [data-dsh-boot]` with class and innerHTML only;
    // keep dynamic phase and progress attributes on `this.card` inside `this.root`.
    this.root = div(this.doc, css.boot)
    this.root.dataset.dshBoot = ''
    this.card = div(this.doc, css.card)
    this.mark = createBrandMark(this.doc)
    this.wordmark = div(this.doc, css.wordmark, 'MISI')
    this.progressTrack = div(this.doc, css.progressTrack)
    this.progressTrack.setAttribute('aria-hidden', 'true')
    this.progressFill = div(this.doc, css.progressFill)
    this.progressTrack.append(this.progressFill)
    this.hint = div(this.doc, css.hint)
    this.hint.setAttribute('role', 'status')
    this.hint.setAttribute('aria-live', 'polite')
    this.counter = div(this.doc, css.counter)
    this.counter.setAttribute('aria-hidden', 'true')
    this.card.append(this.mark, this.wordmark, this.progressTrack, this.hint, this.counter)
    this.root.append(this.card)
    container.append(this.root)
    this.updateProgress()
    this.syncPhase()
  }

  /**
   * Set the number of loader entries represented by the progress indicator.
   * @param total - Complete boot roster size.
   */
  setTotal(total: number): void {
    this.total = Math.max(0, total)
    if (this.total > 0 && this.phase === 'connecting') this.phase = 'loading'
    this.updateProgress()
    if (this.mark.parentElement === this.card) this.syncPhase()
  }

  /**
   * Project one loader entry's fiber state.
   * @param id - Loader entry name.
   * @param state - Projected fiber state.
   */
  setState(id: string, state: LoaderEntryState): void {
    this.states.set(id, state)
    if (state === 'active') this.active.add(id)
    if (this.phase === 'connecting' && state !== 'failed') this.phase = 'loading'
    this.updateProgress()
    this.render()
  }

  /** Complete the progress mark immediately before application handoff. */
  markReady(): void {
    this.phase = 'ready'
    this.updateProgress()
    if (this.mark.parentElement === this.card) this.syncPhase()
  }

  /**
   * Display the boot failure report.
   * @param message - Failure report text.
   */
  fail(message: string): void {
    this.failure = message
    this.render()
  }

  /** Restore the boot page after the carrier has released a failed application mount. */
  restore(): void {
    if (this.root.parentElement !== this.container) this.container.replaceChildren(this.root)
  }

  /** Detach the page before or after the UI renderer takes the mount point. */
  dispose(): void {
    this.root.remove()
  }

  /** Redraw the state-dependent content inside the boot card. */
  private render(): void {
    const failed = [...this.states].filter(([, state]) => state === 'failed').map(([id]) => id)
    if (this.failure === undefined && failed.length === 0) {
      if (this.mark.parentElement !== this.card) {
        this.card.replaceChildren(this.mark, this.wordmark, this.progressTrack, this.hint, this.counter)
      }
      this.syncPhase()
      return
    }
    this.card.dataset.bootPhase = 'failed'
    const report = div(this.doc, css.failed)
    report.setAttribute('role', 'alert')
    report.append(div(this.doc, css.failedTitle, this.messages.failed))
    for (const id of failed) report.append(div(this.doc, css.failedItem, id))
    if (this.failure !== undefined) report.append(div(this.doc, css.failedItem, this.failure))
    this.card.replaceChildren(this.wordmark, report)
  }

  /** Reflect the active boot phase on the card and status hint. */
  private syncPhase(): void {
    this.card.dataset.bootPhase = this.phase
    this.hint.textContent = this.messages[this.phase]
  }

  /** Advance the stroke ratio and numeric counter monotonically as loader entries activate. */
  private updateProgress(): void {
    const ratio = this.phase === 'ready'
      ? 1
      : this.total === 0 ? 0 : Math.min(this.active.size / this.total, 1)
    this.card.style.setProperty('--dsh-boot-progress', String(Math.round(ratio * 1000) / 1000))
    if (this.total === 0) {
      this.counter.textContent = ''
    } else {
      const count = this.phase === 'ready' ? this.total : Math.min(this.active.size, this.total)
      this.counter.textContent = `${String(count)} / ${String(this.total)}`
    }
  }
}
