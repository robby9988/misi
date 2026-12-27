// @vitest-environment jsdom
import { afterEach, describe, expect, it, vi } from 'vitest'
import { BootPage } from '../src/boot-page.ts'

afterEach(() => {
  vi.restoreAllMocks()
  document.documentElement.lang = ''
  document.body.innerHTML = ''
})

function mount() {
  const el = document.createElement('div')
  document.body.append(el)
  return { el, page: new BootPage(el) }
}

describe('BootPage', () => {
  it('draws the Misi M·S connecting skeleton with a hydration-safe root', () => {
    const { el } = mount()
    const root = el.firstElementChild as HTMLElement
    const card = root.firstElementChild as HTMLElement
    const spinner = el.querySelector<HTMLElement>('[data-dsh-boot-spinner]')
    const hint = el.querySelector<HTMLElement>('[role="status"]')

    expect(root.getAttribute('data-dsh-boot')).toBe('')
    expect(Object.keys(root.dataset)).toEqual(['dshBoot'])
    expect(root.getAttribute('style')).toBeNull()
    expect(card.getAttribute('data-boot-phase')).toBe('connecting')
    expect(card.style.getPropertyValue('--dsh-boot-progress')).toBe('0')
    expect(spinner?.querySelectorAll('svg path')).toHaveLength(2)
    expect(spinner?.querySelectorAll('svg circle')).toHaveLength(1)
    expect(hint?.parentElement?.parentElement).toBe(root)
    expect(el.textContent).toContain('MISI')
    expect(hint?.textContent).toBe('Starting workbench…')
  })

  it('tracks deterministic plugin progress and ready completion without replacing the mark', () => {
    const { el, page } = mount()
    const card = el.firstElementChild?.firstElementChild as HTMLElement
    const spinner = el.querySelector<HTMLElement>('[data-dsh-boot-spinner]')
    const hint = el.querySelector<HTMLElement>('[role="status"]')

    page.setTotal(-2)
    expect(card.getAttribute('data-boot-phase')).toBe('connecting')
    page.setTotal(2)
    expect(card.getAttribute('data-boot-phase')).toBe('loading')
    expect(hint?.textContent).toBe('Loading plugins…')
    expect(card.style.getPropertyValue('--dsh-boot-progress')).toBe('0')
    expect(el.textContent).toContain('0 / 2')

    page.setState('a', 'active')
    expect(card.style.getPropertyValue('--dsh-boot-progress')).toBe('0.5')
    expect(el.textContent).toContain('1 / 2')
    page.setState('b', 'loading')
    expect(el.querySelector('[data-dsh-boot-spinner]')).toBe(spinner)
    page.setState('b', 'active')
    expect(card.style.getPropertyValue('--dsh-boot-progress')).toBe('1')
    expect(el.textContent).toContain('2 / 2')

    page.markReady()
    expect(card.getAttribute('data-boot-phase')).toBe('ready')
    expect(hint?.textContent).toBe('Workbench ready')
    expect(el.textContent).not.toContain('Failed to load plugins')
  })

  it('transitions from connecting to loading when an entry state arrives before setTotal and handles zero-total ready', () => {
    const { el, page } = mount()
    const card = el.firstElementChild?.firstElementChild as HTMLElement
    page.setState('early', 'loading')
    expect(card.getAttribute('data-boot-phase')).toBe('loading')
    expect(card.style.getPropertyValue('--dsh-boot-progress')).toBe('0')
    page.markReady()
    expect(card.getAttribute('data-boot-phase')).toBe('ready')
    expect(card.style.getPropertyValue('--dsh-boot-progress')).toBe('1')
  })

  it('selects Chinese or English copy from document language and navigator fallback', () => {
    document.documentElement.lang = 'zh-CN'
    const zhMount = mount()
    expect(zhMount.el.textContent).toContain('正在启动工作台…')
    zhMount.page.setTotal(3)
    expect(zhMount.el.textContent).toContain('正在加载插件…')
    zhMount.page.markReady()
    expect(zhMount.el.textContent).toContain('工作台已就绪')
    zhMount.page.fail('boom')
    expect(zhMount.el.textContent).toContain('插件加载失败')

    document.documentElement.lang = 'en'
    vi.spyOn(navigator, 'language', 'get').mockReturnValue('zh-CN')
    expect(mount().el.textContent).toContain('正在启动工作台…')

    document.documentElement.lang = 'ja'
    expect(mount().el.textContent).toContain('Starting workbench…')
  })

  it('lists failed entries and restores loading content if every failure clears', () => {
    const { el, page } = mount()
    const card = el.firstElementChild?.firstElementChild as HTMLElement
    page.setState('@deepseek-ai/dsh-client-ui-layout', 'failed')
    page.setState('ok', 'active')
    page.setState('@deepseek-ai/dsh-client-ui-tool', 'failed')
    expect(card.getAttribute('data-boot-phase')).toBe('failed')
    expect(el.querySelector('[role="alert"]')).not.toBeNull()
    expect(el.textContent).toContain('@deepseek-ai/dsh-client-ui-layout')
    expect(el.textContent).toContain('@deepseek-ai/dsh-client-ui-tool')
    expect(el.textContent).not.toContain('ok')
    expect(el.textContent).not.toContain('Loading plugins…')

    page.setTotal(2)
    page.markReady()
    expect(el.querySelector('[role="alert"]')).not.toBeNull()

    page.setState('@deepseek-ai/dsh-client-ui-layout', 'active')
    page.setState('@deepseek-ai/dsh-client-ui-tool', 'active')
    expect(el.querySelector('[data-dsh-boot-spinner]')).not.toBeNull()
    expect(card.getAttribute('data-boot-phase')).toBe('ready')
  })

  it('shows the complete sweep report and restores when detached', () => {
    const { el, page } = mount()
    const report = 'web boot: 1 entry did not activate\nx: pending (waiting for service: y)'
    page.fail(report)
    page.setState('a', 'active')
    expect(el.textContent).toContain(report)
    expect(el.textContent).not.toContain('Loading plugins…')

    page.restore()
    expect(el.querySelector('[data-dsh-boot]')).not.toBeNull()
    el.replaceChildren()
    expect(el.childNodes).toHaveLength(0)
    page.restore()
    expect(el.querySelector('[data-dsh-boot]')).not.toBeNull()
  })

  it('detaches on disposal', () => {
    const { el, page } = mount()
    page.dispose()
    expect(el.childNodes).toHaveLength(0)
  })
})
