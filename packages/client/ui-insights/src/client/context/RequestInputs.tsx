/** Per-attempt input metadata inside the context inspector. */

import { useState, type ReactElement } from 'react'
import type { RequestInput, RequestInputItem } from '@deepseek-ai/dsh-session-insights/client'
import type { StatsTranslate } from '../locales.ts'
import { formatDateTimeMs, formatTokens } from '../performance/stats-format.ts'
import css from './ContextSubView.module.css'

const INITIAL_ROWS = 8

interface RequestInputsProps {
  readonly input: RequestInput | null
  readonly loading: boolean
  readonly select: (seq: number | undefined) => void
  readonly t: StatsTranslate
}

function sourceLabel(item: RequestInputItem, t: StatsTranslate): string {
  switch (item.source) {
    case 'request/header': return t('context.tools')
    case 'system-prompt': return t('context.system')
    case 'runtime-context': return t('event.source.runtime')
    case 'time-context': return t('event.source.time')
    case 'agent-instructions': return t('input.instructions')
    case 'skill-catalog': return t('input.skills')
    case 'memory-baseline': return t('input.memory')
    case 'session-reference': return t('input.reference')
    case 'compact-checkpoint': return t('input.checkpoint')
    case 'user': return t('input.user')
    case 'model': return t('input.assistant')
    case 'tool': return item.names[0] === undefined ? item.source : t('input.tool', { name: item.names[0] })
    // Plugins declare additional sources, whose identifiers are useful for diagnosis.
    default: return item.source
  }
}

function InputRows({ items, total, t }: { items: readonly RequestInputItem[]; total: number; t: StatsTranslate }): ReactElement {
  const [expanded, setExpanded] = useState(false)
  const hasOverflow = items.length > INITIAL_ROWS + (items[0]?.role === 'tools' ? 1 : 0)
  const visible = expanded || !hasOverflow ? items : items.filter((item, index) =>
    item.role === 'tools' || index >= items.length - INITIAL_ROWS)
  return (
    <>
      {hasOverflow && (
        <button type="button" aria-expanded={expanded} onClick={() => { setExpanded(!expanded) }}>
          {expanded ? t('input.collapse') : t('input.showAll', { count: items.length })}
        </button>
      )}
      {visible.map(item => (
        <details key={item.seq} className={css.inputRow}>
          <summary>
            <span className={css.inputSource}>{sourceLabel(item, t)}</span>
            <span className={css.inputReason}>{t(`input.${item.reason}`)}</span>
            <span className={css.inputTrack} aria-hidden="true">
              <span className={css.inputFill} style={{ width: `${total === 0 ? 0 : item.estimatedTokens / total * 100}%` }} />
            </span>
            <span className={css.metric}>{t('context.tokens', { count: formatTokens(item.estimatedTokens) })}</span>
          </summary>
          <div className={css.inputMeta}>
            <span>{t('input.version', { seq: item.seq, time: formatDateTimeMs(item.time) })}</span>
            <span>{t('input.source', { source: item.source, role: item.role })}</span>
            <span>{[item.form, ...item.blocks].filter(Boolean).join(' · ')}</span>
          </div>
          {item.declarations && (
            <div className={css.inputNames}>
              {item.toolTokenDelta !== undefined && (
                <div>{t('input.toolDelta', { count: `${item.toolTokenDelta > 0 ? '+' : ''}${formatTokens(item.toolTokenDelta)}` })}</div>
              )}
              {item.pendingTools && item.pendingTools.length > 0 && (
                <div>{t('input.pendingTools', { names: item.pendingTools.join(' · ') })}</div>
              )}
              <ul className={css.declarationList}>
                {item.declarations.toSorted((a, b) => b.estimatedTokens - a.estimatedTokens).map(tool => (
                  <li key={tool.name}>
                    <span>{tool.name}</span>
                    <span>{t(`input.loading.${tool.loading}`)}</span>
                    <span className={css.metric}>{t('context.tokens', { count: formatTokens(tool.estimatedTokens) })}</span>
                  </li>
                ))}
              </ul>
            </div>
          )}
          {!item.declarations && item.names.length > 0 && item.role !== 'tool' && (
            <div className={css.inputNames}>{item.names.join(' · ')}</div>
          )}
        </details>
      ))}
    </>
  )
}

/**
 * Browse settled requests while current session occupancy stays visible above the list.
 * @param props - the last successful observation, navigation state and translated strings.
 * @returns the input inventory or the pre-settlement notice.
 */
export function RequestInputs({ input, loading, select, t }: RequestInputsProps): ReactElement {
  const title = t('input.title')
  if (input === null) {
    return (
      <section className={css.section}>
        <h3>{title}</h3>
        <p className={css.empty}>{t('input.empty')}</p>
      </section>
    )
  }
  const { previousSeq, nextSeq, items } = input
  const total = items.reduce((sum, item) => sum + item.estimatedTokens, 0)
  return (
    <section className={`${css.section} ${css.requestInputs}`} aria-label={title}>
      <div className={css.summaryHeading}>
        <h3>{title} <span className={css.count}>{items.length}</span></h3>
        <div className={css.inputNav}>
          <button type="button" disabled={loading || previousSeq === null} onClick={() => { select(previousSeq ?? undefined) }}>
            {t('input.previous')}
          </button>
          <button type="button" disabled={loading || nextSeq === null} onClick={() => { select(nextSeq ?? undefined) }}>
            {t('input.next')}
          </button>
          <button type="button" disabled={loading || nextSeq === null} onClick={() => { select(undefined) }}>
            {t('input.latest')}
          </button>
        </div>
      </div>
      <div className={css.inputHeading} aria-live="polite">
        <span>{t('input.position', { turn: input.turn, step: input.step, attempt: input.attempt })}</span>
        <span className={css.metric}>#{input.seq}</span>
        <span>{input.provider} / {input.model}</span>
      </div>
      <div className={css.inputTotals}>
        <span>{t('input.estimated', { tokens: formatTokens(total) })}</span>
        <span>{input.reportedTokens === null
          ? t('input.noUsage')
          : t('input.reported', { tokens: formatTokens(input.reportedTokens) })}</span>
      </div>
      <InputRows key={input.seq} items={items} total={total} t={t} />
    </section>
  )
}
