/** Format a repeat notice for the next request, limiting only the displayed arguments. */

import { createUserMessage, type MessageSource } from '@deepseek-ai/dsh-llm/message'
import type { UserMessage } from '@deepseek-ai/dsh-session'
import type { Repeat } from '../output/repeats.ts'

const REMINDER_SOURCE: MessageSource = { kind: 'repeat-tool-reminder' }

/**
 * The gentle first-threshold reminder. Keyed to `thresholds[0]`, not a literal
 * count, so a custom first threshold keeps the gentle-then-detailed escalation.
 */
const GENTLE_REMINDER =
  'You are repeating the exact same tool call with identical arguments. '
  + 'Carefully analyze the previous result before calling again: if the task is '
  + 'not complete, try a different approach or different arguments instead of '
  + 'repeating the call.'

/** The detailed later-threshold reminder naming the tool, the run length, and the canonical arguments. */
function detailedReminder(toolName: string, count: number, canonicalArguments: string): string {
  return 'Repeated tool call detected:\n'
    + `- tool: ${toolName}\n`
    + `- consecutive_calls: ${count}\n`
    + `- arguments: ${canonicalArguments}\n`
    + 'The repeated calls are not making progress. Do not call this tool with '
    + 'these exact arguments again. Inspect the latest result and choose a '
    + 'different action, different arguments, or finish the task if enough '
    + 'evidence has been gathered.'
}

/**
 * Head-truncate the canonical arguments for quoting in the detailed reminder,
 * marking how much was omitted. Bounds only the model-visible text — the
 * chain key always uses the full canonical string.
 */
function previewArguments(canonical: string, cap: number): string {
  if (canonical.length <= cap) return canonical
  return `${canonical.slice(0, cap)}… (+${canonical.length - cap} more chars)`
}

/**
 * Render the first threshold as a gentle notice and later ones with the call details.
 * @param repeat - model call that reached a configured threshold.
 * @param argumentsPreviewChars - maximum canonical argument prefix to quote.
 * @returns a session message with its reminder source and summary.
 */
export function buildReminder(repeat: Repeat, argumentsPreviewChars: number): UserMessage {
  const { toolName, count, canonical, firstThreshold } = repeat
  const text = firstThreshold
    ? GENTLE_REMINDER
    : detailedReminder(toolName, count, previewArguments(canonical, argumentsPreviewChars))
  return createUserMessage({
    content: [{ type: 'text', text }],
    source: { ...REMINDER_SOURCE, form: 'notice', summary: `${toolName} × ${count}` },
  })
}
