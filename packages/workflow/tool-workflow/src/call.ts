/** Workflow arguments and result text shared by tool and job delivery. */

import type { JsonValue } from '@deepseek-ai/dsh-util-values'

/** Validated script inputs and delivery selection. */
export type WorkflowCallArgs = {
  script: string
  meta: {
    name: string
    description: string
    whenToUse?: string
    phases?: { title: string; detail?: string; provider?: string; model?: string }[]
  }
  args?: Record<string, unknown>
  run_in_background?: boolean
}

/**
 * Render the script return value for either delivery mode.
 * @param name - Workflow name.
 * @param agentsStarted - Number of child agents started.
 * @param value - JSON returned by the engine.
 * @param maxChars - Character limit for the JSON portion.
 * @returns Completion text including any truncation notice.
 */
export function renderResult(name: string, agentsStarted: number, value: JsonValue, maxChars: number): string {
  // The engine returns JSON data (null for a valueless script), so stringify never yields undefined.
  const rendered = JSON.stringify(value, null, 2)
  const clipped = rendered.length > maxChars
    ? `${rendered.slice(0, maxChars)}\n… [truncated: ${rendered.length - maxChars} more characters]`
    : rendered
  return `workflow "${name}" completed (${agentsStarted} agent${agentsStarted === 1 ? '' : 's'}).\nReturn value:\n${clipped}`
}
