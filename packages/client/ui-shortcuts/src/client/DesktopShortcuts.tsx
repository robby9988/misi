/** Desktop global shortcut and push-to-talk settings for the host General Settings page. */
import { useEffect, useId, useRef, useState } from 'react'
import { Switch } from '@deepseek-ai/dsh-client-ui-primitives/client'
import type { PropsLocale } from '@deepseek-ai/dsh-client-ui-slots/client'
import type { TranslateNS } from '@deepseek-ai/dsh-client-locale/client'
import { assertNever } from '@deepseek-ai/dsh-util-values'
import {
  getDesktopMultimodalSettings,
  type DesktopMultimodalPreferences,
  type DesktopMultimodalStatus,
  type DesktopPttState,
  type DesktopShortcutState,
} from './desktop-bridge.ts'
import css from './DesktopShortcuts.module.css'

/** Props delivered to the General Settings Desktop shortcuts row. */
export type DesktopShortcutsRowProps = PropsLocale<'shortcuts'>

type Translate = TranslateNS<'shortcuts'>

function errorMessage(failure: unknown): string {
  return failure instanceof Error ? failure.message : String(failure)
}

function shortcutStatusLabel(state: DesktopShortcutState, t: Translate): string {
  switch (state) {
    case 'registered': return t('desktop.status.registered')
    case 'conflict': return t('desktop.status.conflict')
    case 'disabled': return t('desktop.status.disabled')
    case 'unsupported': return t('desktop.status.unsupported')
    default: return assertNever(state, 'desktop shortcut state')
  }
}

function pttStatusLabel(state: DesktopPttState, t: Translate): string {
  switch (state) {
    case 'active': return t('desktop.ptt.active')
    case 'inactive': return t('desktop.ptt.inactive')
    case 'disabled': return t('desktop.ptt.disabled')
    case 'unavailable': return t('desktop.ptt.unavailable')
    default: return assertNever(state, 'desktop push-to-talk state')
  }
}

/**
 * Render Desktop-wide shortcut editors and the Win32 push-to-talk toggle when the preload bridge exists.
 * @param props - localized copy bound to the shortcuts namespace.
 * @returns the settings block, or null on Web and before the first status arrives.
 */
export function DesktopShortcutsRow({ t }: DesktopShortcutsRowProps) {
  const bridge = getDesktopMultimodalSettings()
  const [status, setStatus] = useState<DesktopMultimodalStatus>()
  const [voiceDraft, setVoiceDraft] = useState('')
  const [snapDraft, setSnapDraft] = useState('')
  const [saving, setSaving] = useState(false)
  const [error, setError] = useState('')
  const aliveRef = useRef(true)
  const voiceId = useId()
  const snapId = useId()
  const titleId = useId()

  const applyStatus = (next: DesktopMultimodalStatus): void => {
    setStatus(next)
    setVoiceDraft(next.preferences.voiceToggleAccelerator)
    setSnapDraft(next.preferences.snapAccelerator)
  }

  useEffect(() => {
    aliveRef.current = true
    if (!bridge) return () => { aliveRef.current = false }
    void bridge.getStatus().then((next) => {
      if (aliveRef.current) applyStatus(next)
    }, (failure: unknown) => {
      if (aliveRef.current) setError(t('desktop.loadFailed', { message: errorMessage(failure) }))
    })
    return () => { aliveRef.current = false }
  }, [bridge, t])

  if (!bridge) return null
  if (!status) return error ? <p className={css.error} role="alert">{error}</p> : null

  const update = (patch: Partial<DesktopMultimodalPreferences>): void => {
    setSaving(true)
    setError('')
    void bridge.updatePreferences(patch).then((next) => {
      if (aliveRef.current) applyStatus(next)
    }, (failure: unknown) => {
      if (aliveRef.current) setError(t('desktop.updateFailed', { message: errorMessage(failure) }))
    }).finally(() => { if (aliveRef.current) setSaving(false) })
  }

  const commitVoice = (): void => {
    const next = voiceDraft.trim()
    if (next === status.preferences.voiceToggleAccelerator) { setVoiceDraft(next); return }
    update({ voiceToggleAccelerator: next })
  }

  const commitSnap = (): void => {
    const next = snapDraft.trim()
    if (next === status.preferences.snapAccelerator) { setSnapDraft(next); return }
    update({ snapAccelerator: next })
  }

  const showPtt = status.preferences.win32PttEnabled || status.win32Ptt !== 'unavailable'

  return <section className={css.section} aria-labelledby={titleId}>
    <div className={css.heading}>
      <h4 id={titleId} className={css.title}>{t('desktop.title')}</h4>
      <p className={css.description}>{t('desktop.description')}</p>
    </div>
    <div className={css.row}>
      <div className={css.rowText}>
        <label className={css.label} htmlFor={voiceId}>{t('desktop.voiceShortcut')}</label>
        <p className={css.description}>{t('desktop.shortcutHint')}</p>
      </div>
      <div className={css.control}>
        <span className={css.status} data-status={status.voiceShortcut}>{shortcutStatusLabel(status.voiceShortcut, t)}</span>
        <input
          id={voiceId}
          className={css.input}
          value={voiceDraft}
          maxLength={64}
          disabled={saving}
          placeholder={t('desktop.placeholder')}
          onChange={(event) => { setVoiceDraft(event.target.value) }}
          onBlur={commitVoice}
          onKeyDown={(event) => { if (event.key === 'Enter') event.currentTarget.blur() }}
        />
      </div>
    </div>
    <div className={css.row}>
      <div className={css.rowText}>
        <label className={css.label} htmlFor={snapId}>{t('desktop.snapShortcut')}</label>
        <p className={css.description}>{t('desktop.shortcutHint')}</p>
      </div>
      <div className={css.control}>
        <span className={css.status} data-status={status.snapShortcut}>{shortcutStatusLabel(status.snapShortcut, t)}</span>
        <input
          id={snapId}
          className={css.input}
          value={snapDraft}
          maxLength={64}
          disabled={saving}
          placeholder={t('desktop.placeholder')}
          onChange={(event) => { setSnapDraft(event.target.value) }}
          onBlur={commitSnap}
          onKeyDown={(event) => { if (event.key === 'Enter') event.currentTarget.blur() }}
        />
      </div>
    </div>
    {showPtt && <div className={css.row}>
      <div className={css.rowText}>
        <span className={css.label}>{t('desktop.win32Ptt')}</span>
        <p className={css.description}>{t('desktop.win32PttHint')}</p>
      </div>
      <div className={css.control}>
        <span className={css.status} data-status={status.win32Ptt}>{pttStatusLabel(status.win32Ptt, t)}</span>
        <Switch
          label={t('desktop.win32Ptt')}
          checked={status.preferences.win32PttEnabled}
          disabled={saving}
          onChange={(checked) => { update({ win32PttEnabled: checked }) }}
        />
      </div>
    </div>}
    {error && <p className={css.error} role="alert">{error}</p>}
  </section>
}
