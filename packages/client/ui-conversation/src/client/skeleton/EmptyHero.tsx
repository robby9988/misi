// The composer remains in ConversationRoot so switching out of the blank-draft
// phase does not remount its textarea.

import { useId, type ReactNode, type Ref } from 'react'
import {
  IconChevronDownOutlineRegular,
  IconFolderCloseRegular,
  IconFolderOpenRegular,
  Tooltip,
  MISI_LOGO_VIEWBOX,
  MISI_MS_MARK_M_PATH,
  MISI_MS_MARK_PATH,
  MISI_MS_MARK_S_PATH,
  MISI_MS_MARK_SPARK,
  MISI_MS_MARK_STROKE_WIDTH,
} from '@deepseek-ai/dsh-client-ui-primitives/client'
import { workspaceTitleOf } from '@deepseek-ai/dsh-util-workspace-path'
import type { ConversationContentProps } from '../contract/slots.ts'
import css from './HeroShell.module.css'

/** The owner's locale seat type, passed to hero chrome as a plain prop. */
type HeroTranslate = ConversationContentProps['t']

/**
 * Basename label for the workspace chip (the shared derivation);
 * separator-only paths echo the raw cwd.
 * @param cwd - workspace directory path (non-empty).
 * @returns chip label.
 */
export function workspaceLabel(cwd: string): string {
  const base = workspaceTitleOf(cwd)
  return base !== '' ? base : cwd
}

/**
 * The workspace chip (folder + label + chevron), always interactive: before
 * the first message the workspace stays switchable — picking another one
 * moves the New Session flow to that workspace's blank session. Without a
 * label the chip renders its placeholder state: closed folder + the
 * "Choose workspace" call to action.
 * @param props.label - chip label (see {@link workspaceLabel}); omitted → placeholder.
 * @param props.menuOpen - menu expansion echo.
 * @param props.onClick - menu toggle.
 * @returns the chip button element.
 */
export function WorkspaceChip({ buttonRef, label, menuOpen = false, onClick, t }: {
  buttonRef?: Ref<HTMLButtonElement>
  label?: string | undefined
  menuOpen?: boolean
  onClick?: () => void
  t: HeroTranslate
}) {
  const labelId = useId()
  const action = t('hero.chooseWorkspace')
  return (
    <Tooltip label={label ?? action} onlyWhenClipped disabled={menuOpen} delayMs={500} portal>
      <button
        ref={buttonRef}
        type="button"
        className={css.workspace}
        aria-label={action}
        aria-describedby={label === undefined ? undefined : labelId}
        aria-haspopup="menu"
        aria-expanded={menuOpen}
        onClick={onClick}
      >
        {label === undefined
          ? <IconFolderCloseRegular className={css.folder} size={16} />
          : <IconFolderOpenRegular className={css.folder} size={16} />}
        <span id={labelId} className={css.workspaceLabel}>{label ?? action}</span>
        <IconChevronDownOutlineRegular className={css.chevron} size={12} />
      </button>
    </Tooltip>
  )
}

/** The composer stack owns the workspace controls beside the Hero. */
export interface HeroShellProps {
  /** The owner's locale seat, passed down as a plain prop. */
  t: HeroTranslate
  /** Authorized renderer for the hero brand-mark slot. */
  renderSlot: ConversationContentProps['renderSlot']
  /** Optional headline supplied by the embedding view. */
  headline?: string | undefined
  /** Overlay content after the stack (modals). */
  children?: ReactNode
}

/**
 * Render the 34px M·S mark with a continuous hover trace over the two resting strokes.
 * @returns the decorative hero mark.
 */
function HeroMisiMark() {
  return (
    <svg
      className={css.mark}
      width={34}
      height={34}
      viewBox={`0 0 ${MISI_LOGO_VIEWBOX.width} ${MISI_LOGO_VIEWBOX.height}`}
      fill="none"
      strokeWidth={MISI_MS_MARK_STROKE_WIDTH}
      strokeLinecap="round"
      strokeLinejoin="round"
      aria-hidden="true"
    >
      <g>
        <path d={MISI_MS_MARK_M_PATH} stroke="var(--dsh-brand-mark-ink, currentColor)" />
        <path d={MISI_MS_MARK_S_PATH} stroke="var(--dsh-brand-mark-path, currentColor)" />
      </g>
      <path className={css.markPath} d={MISI_MS_MARK_PATH} pathLength={100} />
      <circle className={css.markSpark} {...MISI_MS_MARK_SPARK} />
    </svg>
  )
}

/**
 * Render the hero chrome (headline only; no composer, no workspace row).
 * @param props - see {@link HeroShellProps}.
 * @returns the centered hero element tree.
 */
export function HeroShell({ t, renderSlot, headline, children }: HeroShellProps) {
  return (
    <div className={css.root}>
      <div className={css.stack}>
        <div className={css.headline}>
          <span className={css.markHitbox}>
            {renderSlot('conversation.hero.brand.mark', { size: 34 }, {
              fallback: <HeroMisiMark />,
            })}
          </span>
          <span className={css.titleGroup}>{headline ?? t('hero.headline')}</span>
        </div>
      </div>
      {children}
    </div>
  )
}
