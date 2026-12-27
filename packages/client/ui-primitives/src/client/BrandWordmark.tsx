/** Misi letterforms with an optional leading M·S mark. */
import type { IconProps } from './icons/props.ts'
import { MISI_WORDMARK_PATHS, MisiLogo } from './MisiLogo.tsx'

/** Display options for the official Misi brand wordmark. */
export interface BrandWordmarkProps extends IconProps {
  /** Whether to include the leading M·S mark. Defaults to true. */
  includeMark?: boolean | undefined
}

/**
 * Render the official Misi wordmark lockup.
 * @param props.size - height in px (default 24; width follows the selected artwork).
 * @param props.className - extra class for layout placement.
 * @param props.includeMark - whether to include the leading brand mark.
 * @returns the wordmark svg (aria-hidden decorative brand art).
 */
export function BrandWordmark({ size = 24, className, includeMark = true }: BrandWordmarkProps) {
  const width = includeMark ? 96 : 66
  return (
    <svg
      width={(size * width) / 24}
      height={size}
      className={className}
      viewBox={includeMark ? '0 0 96 24' : '30 0 66 24'}
      fill="none"
      aria-hidden="true"
    >
      {includeMark && <MisiLogo variant="mark" size={24} />}
      <g transform="translate(31 4.5) scale(0.47)" fill="currentColor">
        {MISI_WORDMARK_PATHS.map((d, index) => <path key={index} d={d} />)}
      </g>
    </svg>
  )
}
