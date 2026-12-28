/** Single-line titles with script-aware typography and an optional code reference. */
import { useMemo, type MouseEventHandler } from 'react'
import clsx from 'clsx'
import css from './TypesetTitle.module.css'

/** One run of graphemes sharing a typographic role. */
export interface TitleToken {
  kind: 'cjk' | 'latin' | 'digit' | 'noise' | 'space' | 'other'
  text: string
}

const graphemes = new Intl.Segmenter('und', { granularity: 'grapheme' })

function kindOf(text: string): TitleToken['kind'] {
  if (/^\p{Script=Latin}/u.test(text)) return 'latin'
  if (/^\p{Decimal_Number}/u.test(text)) return 'digit'
  if (/^[\p{Script=Han}\p{Script=Hiragana}\p{Script=Katakana}\p{Script=Hangul}]/u.test(text)) return 'cjk'
  if (/^[-_/\\:#()]$/u.test(text)) return 'noise'
  if (/^\s/u.test(text)) return 'space'
  return 'other'
}

/**
 * Split a title without normalizing its text or dividing a grapheme.
 * @param title - original display title.
 * @returns adjacent runs whose text concatenates to the input.
 */
export function segmentTitle(title: string): TitleToken[] {
  const tokens: TitleToken[] = []
  for (const { segment } of graphemes.segment(title)) {
    const kind = kindOf(segment)
    const last = tokens.at(-1)
    if (last?.kind === kind) last.text += segment
    else tokens.push({ kind, text: segment })
  }
  return tokens
}

// Bound the basename at both ends so a suffix inside a package or filename never wins.
const reference = new RegExp(
  String.raw`(?<![\w.-])(?:[\w-][\w.-]*\.(?:[cm]?[jt]sx?|s?css|html|mdx?|json|ya?ml|toml|vue|rs|py|go|cpp|h)|ui-\w+(?:-\w+)*)(?![\w-]|\.\w)`
  + String.raw`|#\d+(?!\w)`,
  'giu',
)

/**
 * Move the last recognized filename, ui-* package or issue number to the end for display.
 * @param title - unmodified title, including any surrounding prose.
 * @returns intent and optional reference. A standalone reference stays in the intent.
 */
export function extractTailAnchor(title: string): { intent: string; anchor?: string } {
  const match = Array.from(title.matchAll(reference)).at(-1)
  if (!match) return { intent: title }
  const [anchor] = match
  let before = title.slice(0, match.index)
  let after = title.slice(match.index + anchor.length)
  if (before.endsWith('(') && after.startsWith(')')) {
    before = before.slice(0, -1)
    after = after.slice(1)
  }
  const space = /\s$/u.test(before) || /^\s/u.test(after) ? ' ' : ''
  const intent = (before.trimEnd() + space + after.trimStart()).trim()
  return intent === '' ? { intent: title } : { intent, anchor }
}

function typeset(intent: string) {
  const tokens = segmentTitle(intent)
  const compact = tokens.every(({ kind }) => kind === 'latin' || kind === 'digit' || kind === 'space')
  if (compact) return <span className={clsx(css.intent, css.compact)}>{intent}</span>
  return (
    <span className={css.intent}>
      {tokens.map(({ kind, text }, index) => {
        if (kind === 'noise') return <span key={index} className={css.noise}>{text}</span>
        if (kind === 'latin' || kind === 'digit') return <span key={index} className={css.compact}>{text}</span>
        return text
      })}
    </span>
  )
}

/**
 * Render a fading single-line label. Use the original title for commands and accessible names.
 * @param props.title - full user or application label.
 * @param props.extractAnchor - separate a reference from the prose, disabled for literal names.
 * @param props.className - outer layout and text style.
 * @param props.onMouseDown - optional press handler for the entire title.
 * @param props.onDoubleClick - optional activation handler for both title parts.
 * @returns a flexible title with a trailing monospace reference when present.
 */
export function TypesetTitle({ title, extractAnchor = true, className, onMouseDown, onDoubleClick }: {
  title: string
  extractAnchor?: boolean
  className?: string | undefined
  onMouseDown?: MouseEventHandler<HTMLSpanElement>
  onDoubleClick?: MouseEventHandler<HTMLSpanElement> | undefined
}) {
  const { label, anchor } = useMemo(() => {
    const { intent, anchor } = extractAnchor ? extractTailAnchor(title) : { intent: title, anchor: undefined }
    return { label: typeset(intent), anchor }
  }, [title, extractAnchor])
  return (
    <span className={clsx(css.root, className)} onMouseDown={onMouseDown} onDoubleClick={onDoubleClick}>
      {label}
      {anchor !== undefined && <bdi className={css.anchor}>{anchor}</bdi>}
    </span>
  )
}
