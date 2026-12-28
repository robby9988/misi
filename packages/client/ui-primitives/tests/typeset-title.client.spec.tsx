// @vitest-environment jsdom
import { cleanup, fireEvent, render } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { TypesetTitle, extractTailAnchor, segmentTitle } from '../src/client/TypesetTitle.tsx'

afterEach(cleanup)

describe('segmentTitle', () => {
  it('preserves accents, emoji sequences and supplementary CJK characters', () => {
    const title = '修改𠮷かな한글 Cafe\u0301-_/\\:#()23👩🏽‍💻🇨🇳'
    const tokens = segmentTitle(title)
    expect(tokens).toEqual([
      { kind: 'cjk', text: '修改𠮷かな한글' },
      { kind: 'space', text: ' ' },
      { kind: 'latin', text: 'Cafe\u0301' },
      { kind: 'noise', text: '-_/\\:#()' },
      { kind: 'digit', text: '23' },
      { kind: 'other', text: '👩🏽‍💻🇨🇳' },
    ])
    expect(tokens.map(token => token.text).join('')).toBe(title)
    expect(segmentTitle('')).toEqual([])
  })
})

describe('extractTailAnchor', () => {
  it.each(['', '优化侧栏', 'Plain English', '🪶', 'DESIGN.md', ' (#42) ', 'ui-workspace', 'x.ts.bak', 'aui-chat', '#123abc'])(
    'keeps %j intact without a separate intent and reference',
    (title) => { expect(extractTailAnchor(title)).toEqual({ intent: title }) },
  )

  it.each([
    ['修复Rows.ts布局', '修复布局', 'Rows.ts'],
    ['Review DESIGN.md for mobile', 'Review for mobile', 'DESIGN.md'],
    ['Polish (ui-chat) list', 'Polish list', 'ui-chat'],
    ['Adjust HeroShell.module.css', 'Adjust', 'HeroShell.module.css'],
    ['ui-theme vs ui-sidebar', 'ui-theme vs', 'ui-sidebar'],
    ['Landing.tsx 🧑‍💻 #123', 'Landing.tsx 🧑‍💻', '#123'],
    ['#7 重试', '重试', '#7'],
  ])('separates the last complete reference in %j', (title, intent, anchor) => {
    expect(extractTailAnchor(title)).toEqual({ intent, anchor })
  })

  it('keeps activation on both parts and preserves literal Workspace names', () => {
    const press = vi.fn()
    const rename = vi.fn()
    const title = '修复 api_2 / DESIGN.md 中文'
    const view = render(<TypesetTitle title={title} onMouseDown={press} onDoubleClick={rename} />)
    expect(view.container.textContent).toBe('修复 api_2 / 中文DESIGN.md')
    fireEvent.mouseDown(view.getByText('api'))
    fireEvent.doubleClick(view.getByText('DESIGN.md'))
    expect(press).toHaveBeenCalledOnce()
    expect(rename).toHaveBeenCalledOnce()
    view.rerender(<TypesetTitle title={title} extractAnchor={false} />)
    expect(view.container.textContent).toBe(title)
    expect(view.container.querySelector('bdi')).toBeNull()
    view.rerender(<TypesetTitle title="Version 2" />)
    expect(view.getByText('Version 2')).toBeTruthy()
  })
})
