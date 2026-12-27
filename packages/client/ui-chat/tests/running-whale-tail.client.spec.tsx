// @vitest-environment jsdom

import { cleanup, render } from '@testing-library/react'
import { afterEach, describe, expect, it } from 'vitest'
import { MISI_MS_MARK_M_PATH, MISI_MS_MARK_PATH, MISI_MS_MARK_S_PATH } from '@deepseek-ai/dsh-client-ui-primitives/client'
import { RunningWhaleTail } from '../src/client/chat/RunningWhaleTail.tsx'

afterEach(cleanup)

describe('RunningWhaleTail', () => {
  it('traces the full M·S stroke over the static mark without SMIL or inline styles', () => {
    const view = render(<RunningWhaleTail />)
    const icon = view.container.firstElementChild!
    expect(icon.tagName).toBe('SPAN')
    expect(icon.getAttribute('aria-hidden')).toBe('true')
    expect(icon.children).toHaveLength(1)
    const svg = icon.querySelector('svg')!
    expect(icon.firstElementChild).toBe(svg)
    expect(svg.getAttribute('viewBox')).toBe('0 0 100 100')
    expect(svg.getAttribute('stroke-width')).toBe('6.8')
    expect(svg.getAttribute('stroke-linecap')).toBe('round')
    expect(svg.getAttribute('stroke-linejoin')).toBe('round')
    expect([...svg.querySelectorAll('path')].map(path => path.getAttribute('d'))).toEqual([
      MISI_MS_MARK_M_PATH, MISI_MS_MARK_S_PATH, MISI_MS_MARK_PATH,
    ])
    expect(svg.querySelector('path[pathLength="100"]')?.getAttribute('d')).toBe(MISI_MS_MARK_PATH)
    const spark = svg.querySelector('circle')!
    expect(spark.getAttribute('cx')).toBe('50')
    expect(spark.getAttribute('cy')).toBe('17')
    expect(spark.getAttribute('r')).toBe('5.8')
    expect(view.container.querySelector('animate')).toBeNull()
    expect(view.container.querySelector('[style]')).toBeNull()
  })
})
