/** Shared facts passed from repeat detection to reminder rendering. */

/** Full call identity at a reminder threshold, before any display truncation. */
export interface Repeat {
  toolName: string
  count: number
  canonical: string
  firstThreshold: boolean
}
