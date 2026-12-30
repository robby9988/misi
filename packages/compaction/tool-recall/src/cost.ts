/** Sizes of original context results under the context_read pagination rules. */

/**
 * Count lines and recovery pages using the same units as context_read.
 * @param text - Complete recorded result, including line separators.
 * @param maxReadChars - Positive page limit in Unicode code points.
 * @returns Line count and pages needed to read the entire result, including an empty first page.
 */
export function resultSize(text: string, maxReadChars: number): { lines: number; readPages: number } {
  let lines = 1
  let points = 0
  for (const point of text) {
    points++
    if (point === '\n') lines++
  }
  return { lines, readPages: Math.max(1, Math.ceil(points / maxReadChars)) }
}
