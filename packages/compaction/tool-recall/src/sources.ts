/** Local producer messages that context tools may inspect or fold. */
import type { SessionEvent } from '@deepseek-ai/dsh-session'
import { contextSources } from './search.ts'

type SourceName = Exclude<typeof contextSources[number], 'tool'>
type InputEvent = SessionEvent<'user/message'>


/**
 * Identify injected messages available for local context lookup.
 * @param kind - Recorded user message kind.
 * @returns Whether this producer exposes historical text.
 */
export function sourceName(kind: string): kind is SourceName {
  return kind !== 'tool' && contextSources.some(name => name === kind)
}

/**
 * Restrict input replacement to skill catalogs and memory baselines.
 * @param kind - Recorded user message kind.
 * @returns Whether this producer permits replacement.
 */
export function foldable(kind: string): kind is 'skill-catalog' | 'memory-baseline' {
  return kind === 'skill-catalog' || kind === 'memory-baseline'
}

/**
 * Format a folded input with its producer and recovery instructions.
 * @param event - Original injected message.
 * @returns Recoverable text retaining the original number.
 */
export function reference(event: InputEvent): { type: 'text'; text: string }[] {
  const text = `[Context #${event.seq} hidden. Use context_read with seq ${event.seq} to recover the original ${event.data.source.kind}.]`
  return [{ type: 'text' as const, text }]
}
