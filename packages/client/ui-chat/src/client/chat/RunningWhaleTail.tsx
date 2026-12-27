/** Inline Misi M·S indicator for the running Chat status. */
import {
  MISI_LOGO_VIEWBOX,
  MISI_MS_MARK_M_PATH,
  MISI_MS_MARK_PATH,
  MISI_MS_MARK_S_PATH,
  MISI_MS_MARK_SPARK,
  MISI_MS_MARK_STROKE_WIDTH,
} from '@deepseek-ai/dsh-client-ui-primitives/client'
import css from './ChatView.module.css'

/**
 * Render the running mark with a continuous trace over its two resting strokes.
 * @returns a decorative SVG that stays static in reduced-motion and forced-colors modes.
 */
export function RunningWhaleTail() {
  return (
    <span className={css.runningIcon} aria-hidden="true">
      <svg
        className={css.runningSvg}
        width="100%"
        height="100%"
        viewBox={`0 0 ${MISI_LOGO_VIEWBOX.width} ${MISI_LOGO_VIEWBOX.height}`}
        fill="none"
        strokeWidth={MISI_MS_MARK_STROKE_WIDTH}
        strokeLinecap="round"
        strokeLinejoin="round"
      >
        <g className={css.runningPathBase}>
          <path d={MISI_MS_MARK_M_PATH} stroke="var(--dsh-brand-mark-ink, currentColor)" />
          <path d={MISI_MS_MARK_S_PATH} stroke="var(--dsh-brand-mark-path, currentColor)" />
        </g>
        <path className={css.runningPathPulse} d={MISI_MS_MARK_PATH} pathLength={100} />
        <circle className={css.runningSpark} {...MISI_MS_MARK_SPARK} />
      </svg>
    </span>
  )
}
