/**
 * The dropdown card's viewport cap as CSS text. CSS Modules resolve to
 * class-name maps in the component suites, so a missing or wrong declaration
 * leaves `atoms.client.spec.tsx` — which asserts placement and the
 * `scrollable` class — passing while the card still overflows a phone screen.
 * Only the stylesheet can prove which viewport unit caps it.
 */
import { readFileSync } from 'node:fs'
import { fileURLToPath } from 'node:url'
import { describe, expect, it } from 'vitest'

const css = readFileSync(fileURLToPath(new URL('../src/client/Menu.module.css', import.meta.url)), 'utf8')

/** Every `max-height` value of the `.scrollable` rule, in source order. */
function maxHeights(): string[] {
  const rule = /\.scrollable\s*\{([^}]*)\}/.exec(css)
  if (rule === null) throw new Error('Menu.module.css has no .scrollable rule')
  return [...(rule[1] ?? '').matchAll(/max-height:\s*([^;]+);/g)].map(match => (match[1] ?? '').trim())
}

describe('Menu.module.css', () => {
  it('keeps anchor insets linear for scroll compensation and tries vertical bounds before clearing alignment', () => {
    const insets = [...css.matchAll(/(?:top|bottom|left|right):\s*([^;]*anchor\([^;]+);/g)]
    expect(insets.length).toBeGreaterThan(0)
    for (const [, value] of insets) expect(value).not.toMatch(/\b(?:min|max|clamp)\(/)
    expect(css).toMatch(/\.portal \{[^}]*position-try-fallbacks:[^;]*--dsh-menu-window, --dsh-menu-wide-window;/)
    expect(css).toMatch(/@position-try --dsh-menu-window \{\s*top: var\(--dsh-menu-window-top\);\s*bottom: 12px;/)
    expect(css).toMatch(
      /\[data-submenu-layout='side'\] \{[^}]*position-try-fallbacks: --dsh-submenu-left, --dsh-submenu-low, --dsh-submenu-low-left;/,
    )
  })

  it('caps the scrolling list against the dynamic viewport, with a plain-vh fallback', () => {
    // The fallback first: a browser that drops `dvh` keeps the layout-viewport
    // cap, and mobile browser chrome can then only hide the card's far edge.
    expect(maxHeights()).toEqual([
      'calc(100vh - 12px - max(12px, var(--dsh-frame-overlay-top, 12px)))',
      'calc(100dvh - 12px - max(12px, var(--dsh-frame-overlay-top, 12px)))',
    ])
  })

  it('scrolls the rows inside the cap so the pinned footer stays visible', () => {
    expect(css).toMatch(/\.scrollable \.viewport \{[^}]*overflow-y: auto/)
  })

  it('limits the scrolling rows to the requested count at the current row height', () => {
    expect(css).toMatch(/\.viewport \{[^}]*max-height: calc\(var\(--dsh-menu-visible-rows\) \* var\(--dsh-menu-row-height\)\)/)
  })
})
