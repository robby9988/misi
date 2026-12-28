/** Foreground runs follow the calling step through cancellation and cleanup. */

import type { Context } from '@deepseek-ai/cordis'
import type { Agent } from '@deepseek-ai/dsh-agent'
import type { JsonValue } from '@deepseek-ai/dsh-util-values'
import { WorkflowError } from '@deepseek-ai/dsh-workflow'
import type { WorkflowResult } from '@deepseek-ai/dsh-workflow'
import type { WorkflowRunId } from '@deepseek-ai/dsh-workflow/types'
import type { WorkflowCallArgs } from '../call.ts'
import type { WorkflowRecorder } from '../recording/session.ts'

/** A non-`completed` stop reason means the script did not finish cleanly. */
function stopReasonError(result: WorkflowResult): WorkflowError | undefined {
  switch (result.stopReason) {
    case 'completed':
      return undefined
    case 'cancelled':
      return new WorkflowError(`workflow run was cancelled${result.error !== undefined ? ` (${result.error})` : ''}`, 'CANCELLED')
    case 'error':
      return new WorkflowError(`workflow run failed: ${result.error ?? 'unknown error'}`, result.errorCode ?? 'RUN_FAILED')
    /* v8 ignore start -- defensive: WorkflowStopReason is a closed union, exhaustive by construction; a future variant fails here loudly */
    default:
      return new WorkflowError(`workflow run ended abnormally (${String(result.stopReason satisfies never)})`, 'RUN_FAILED')
    /* v8 ignore stop */
  }
}

/**
 * Await a script and dispose its children before releasing the tool call.
 * @param ctx - Plugin context providing the workflow engine.
 * @param args - Validated tool arguments.
 * @param parent - Agent responsible for the script's children.
 * @param signal - Cancellation signal of the calling step.
 * @param recorder - Durable recorder for top-level calls.
 * @returns The structured foreground result.
 */
export async function runForeground(
  ctx: Context,
  args: WorkflowCallArgs,
  parent: Agent,
  signal: AbortSignal,
  recorder: WorkflowRecorder | undefined,
): Promise<{ kind: 'foreground'; runId: WorkflowRunId; agentsStarted: number; result: JsonValue }> {
  const run = ctx.workflowEngine.start({
    script: args.script,
    meta: args.meta,
    ...args.args !== undefined ? { args: args.args } : {},
    parent,
    signal,
  })
  // The engine publishes member events after start() returns and this run record is active.
  recorder?.start(parent.session, run)

  // Bridge the tool's abort signal to the run: if the parent step is aborted while the
  // script is in flight, cancel the whole run. The signal also enters the engine directly, but
  // this local bridge preserves the tool contract even if an implementation ignores it.
  const onAbort = (): void => { run.cancel('parent step aborted') }
  signal.addEventListener('abort', onAbort, { once: true })

  let result: WorkflowResult | undefined
  try {
    result = await run.result
    const error = stopReasonError(result)
    if (error !== undefined) {
      // Caller cancellation keeps the registry's AbortError identity; any
      // other non-clean finish becomes a coded isError result. Report the
      // reason, not partial output.
      signal.throwIfAborted()
      throw error
    }
    return {
      kind: 'foreground',
      runId: run.id,
      agentsStarted: result.agentsStarted,
      result: result.value as JsonValue,
    }
  } finally {
    signal.removeEventListener('abort', onAbort)
    try {
      // Keep member listeners alive through disposal: an engine may
      // synthesize cancelled member endings while reaching quiescence.
      await run.dispose()
      if (recorder) {
        /* v8 ignore next -- WorkflowRun.result never rejects by contract, so result is assigned before finally. */
        if (result === undefined) throw new WorkflowError('workflow run settled without a result', 'RUN_FAILED')
        recorder.finish(run.id, result.stopReason)
      }
    } finally {
      recorder?.abandon(run.id)
    }
  }
}
