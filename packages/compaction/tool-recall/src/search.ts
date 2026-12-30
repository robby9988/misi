/** Literal search over the same eligible context as context_read. */
import type { ResolvedToolRecallConfig } from './config.ts'
import { resultSize } from './cost.ts'
import { RecallError } from './errors.ts'
import { buildSnippet } from './recall.ts'

/** Session message origins exposed by the context tools. */
export const contextSources = ['tool', 'skill-catalog', 'skill-invocation', 'memory-baseline', 'agent-instructions'] as const

interface Result {
  source: typeof contextSources[number]
  event: { seq: number }
  name: string
  text: string
  hidden: boolean
}

interface Search {
  query: string
  seq?: number
  contextLines?: number
  cursor?: { seq: number; line: number }
}

// Grow from the hit so an exceptionally long neighbor cannot displace it.
function excerpt(lines: string[], index: number, match: RegExpExecArray, radius: number, budget: number) {
  const text = lines[index] ?? ''
  if (text.length > budget) {
    return { startLine: index + 1, excerpt: buildSnippet(text, match.index, match[0].length, budget) }
  }
  let left = index
  let right = index
  let remaining = budget - text.length
  for (let distance = 1; distance <= radius; distance++) {
    const before = lines[index - distance]
    const after = lines[index + distance]
    const takeBefore = left === index - distance + 1 && before !== undefined && before.length < remaining
    if (takeBefore) {
      left--
      remaining -= before.length + 1
    }
    const takeAfter = right === index + distance - 1 && after !== undefined && after.length < remaining
    if (takeAfter) {
      right++
      remaining -= after.length + 1
    }
    if (!takeBefore && !takeAfter) break
  }
  return { startLine: left + 1, excerpt: lines.slice(left, right + 1).join('\n') }
}

/**
 * Continue from the first omitted matching line.
 * @param results - Caller-owned eligible results, newest first.
 * @param args - Literal query, optional scope and continuation.
 * @param config - Existing page and excerpt budgets.
 * @returns Original one-based line numbers, matching excerpts and the next cursor.
 */
export function searchResults(results: Iterable<Result>, args: Search, config: ResolvedToolRecallConfig): {
  hits: {
    seq: number
    source: Result['source']
    tool: string
    hidden: boolean
    line: number
    startLine: number
    excerpt: string
  }[]
  next: { seq: number; line: number } | null
} {
  const { query, seq, contextLines = 0, cursor } = args
  const budget = Math.min(config.maxReadChars - 6, config.snippetContextChars)
  if (!query.trim() || /[\r\n]/u.test(query) || query.length > budget) {
    throw new RecallError(`Use a single nonblank line of at most ${budget} UTF-16 units.`, 'RECALL_INVALID_ARGS')
  }
  if (!Number.isSafeInteger(contextLines) || contextLines < 0
    || (cursor && (!Number.isSafeInteger(cursor.line) || cursor.line < 1))) {
    throw new RecallError('Use nonnegative contextLines and a positive cursor line.', 'RECALL_INVALID_ARGS')
  }
  const literal = new RegExp(query.replace(/[.*+?^{}$()|[\]\\]/gu, '\\$&'), 'iu')
  const hits = []
  let remaining = config.maxReadChars
  let seeking = cursor !== undefined
  let found = false
  for (const item of results) {
    const id = item.event.seq
    if (seq !== undefined && id !== seq) continue
    if (seeking && id !== cursor?.seq) continue
    const start = seeking && cursor ? cursor.line - 1 : 0
    seeking = false
    found = true
    const lines = item.text.split('\n')
    if (start >= lines.length) throw new RecallError('Cursor line is out of range.', 'RECALL_INVALID_ARGS')
    for (let i = start; i < lines.length; i++) {
      const match = literal.exec(lines[i] ?? '')
      if (!match) continue
      const line = i + 1
      if (hits.length >= config.defaultSearchLimit || remaining < budget + 6) {
        return { hits, next: { seq: id, line } }
      }
      const window = excerpt(lines, i, match, contextLines, budget)
      remaining -= window.excerpt.length
      hits.push({ seq: id, source: item.source, tool: item.name, hidden: item.hidden, line, ...window })
    }
  }
  if (seeking || (seq !== undefined && !found)) {
    throw new RecallError('Result unavailable. Restart the search or check context_list.', 'RECALL_INVALID_ARGS')
  }
  return { hits, next: null }
}

/**
 * Search the final recorded text because presentation metadata may predate result policies.
 * @param seq - Original result number.
 * @param text - Recorded file window.
 * @param selection - File query and window bounds.
 * @param config - Excerpt and page limits.
 * @returns File matches with line coordinates, or undefined for an unrecognized window.
 */
export function selectedText(
  seq: number, text: string, selection: { query: string; contextLines: number; offset: number; totalLines: number },
  config: ResolvedToolRecallConfig,
): string | undefined {
  const { query, contextLines, offset, totalLines } = selection
  const lines = text.split('\n')
  if (lines[2] !== '<content>' || lines.at(-1) !== '</content>') return
  const rows: string[] = []
  for (const line of lines.slice(3, -2)) {
    if (!line) continue
    const prefix = `${offset + rows.length}: `
    if (!line.startsWith(prefix)) return
    rows.push(line.slice(prefix.length))
  }
  const scope = {
    seq, offset, recordedLines: rows.length, totalLines, footer: lines.at(-2),
    readPages: resultSize(text, config.maxReadChars).readPages, searchPageHits: config.defaultSearchLimit,
  }
  const label = `[Read matches #${seq}; context_read uses resultLine, not fileLine]\n`
  const budget = Math.min(config.maxReadChars - 6, config.snippetContextChars)
  if (query.length > budget) return label + JSON.stringify({ ...scope, error: `Use context_search with at most ${budget} UTF-16 units.` })
  const page = searchResults([{ event: { seq }, source: 'tool', name: 'read', text: rows.join('\n'), hidden: true }], { query, contextLines }, config)
  return label + JSON.stringify({
    ...scope,
    hits: page.hits.map(hit => ({
      fileLine: offset + hit.line - 1, resultLine: hit.line + 3,
      excerptStartFileLine: offset + hit.startLine - 1, excerpt: hit.excerpt,
    })),
    nextFileLine: page.next ? offset + page.next.line - 1 : null,
  })
}
