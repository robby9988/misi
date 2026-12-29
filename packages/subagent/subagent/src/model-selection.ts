/** Model selection resolved before a local child is created or restored. */

import type { Context } from '@deepseek-ai/cordis'
import type { AgentOptions, ModelSelection } from '@deepseek-ai/dsh-agent'
import type { ContinuableSubagentDescriptorData } from './descriptor.ts'
import { SubagentError } from './error.ts'

/**
 * Require the complete initial selection before publishing a child.
 * @param options - resolved child options captured from its creator and explicit overrides.
 * @returns the detached model selection, excluding activation controls.
 * @throws {SubagentError} with MODEL_UNAVAILABLE when the provider or model is absent.
 */
export function requireInitialModel(options: AgentOptions): ModelSelection {
  const { provider, model, reasoningEffort } = options
  if (!provider || !model) {
    throw new SubagentError(
      'subagent startup requires a provider and model; select both before creating a child',
      'MODEL_UNAVAILABLE',
    )
  }
  return { provider, model, ...reasoningEffort === undefined ? {} : { reasoningEffort } }
}

/**
 * Build the Agent options for restoring a saved child. The restored Agent reads
 * its recorded choice from the child's own log first; a historical descriptor
 * route applies only when that log records neither a choice nor a request.
 * @param descriptor - continuable descriptor from the child's own log.
 * @param recorded - the observed log's next choice, or none.
 * @param selecting - choice a maintenance restore is about to record; it supplies the route only when neither source has one.
 * @returns Agent options carrying the descriptor's historical route or the selecting choice, if any.
 * @throws {SubagentError} with NOT_RESUMABLE when no source supplies a complete model.
 */
export function restorationOptions(
  descriptor: ContinuableSubagentDescriptorData,
  recorded: ModelSelection | null | undefined,
  selecting?: ModelSelection,
): AgentOptions {
  const { agentProvider: provider, agentModel: model, agentReasoningEffort: reasoningEffort } = descriptor
  if (recorded == null && (!provider || !model)) {
    if (selecting !== undefined) return { ...selecting }
    throw new SubagentError(
      'subagent has no complete saved model selection and cannot be resumed; select its model or create a new child',
      'NOT_RESUMABLE',
    )
  }
  return {
    ...provider === undefined ? {} : { provider },
    ...model === undefined ? {} : { model },
    ...reasoningEffort === undefined ? {} : { reasoningEffort },
  }
}

/**
 * Validate a selected route without storing adapter defaults.
 * @param ctx - parent context at creation, manager context for later changes.
 * @param selection - complete route and requested reasoning controls.
 * @param signal - startup or maintenance cancellation, which takes priority on failure.
 * @throws SubagentError if the service is unavailable, or the adapter failure.
 */
export async function validateModelSelection(ctx: Context, selection: ModelSelection, signal: AbortSignal): Promise<void> {
  const llm = ctx.get('llm')
  if (llm === undefined) {
    throw new SubagentError('cannot validate the selected subagent model because the LLM service is unavailable', 'MODEL_UNAVAILABLE')
  }
  try {
    await llm.resolveCallConfig(selection, signal)
  } catch (error: unknown) {
    signal.throwIfAborted()
    throw error
  }
}

/**
 * Reject explicitly unsupported image input while the caller holds inbox admission.
 * @param ctx - manager context owning the model service.
 * @param selection - target Agent's current route. Missing routes defer validation to projection.
 * @param signal - cancellation for the model information query.
 * @throws SubagentError when a known modality list excludes images.
 */
export async function assertImageCapable(ctx: Context, selection: ModelSelection | undefined, signal: AbortSignal): Promise<void> {
  if (selection === undefined) return
  const { provider, model } = selection
  const llm = ctx.get('llm')
  /* v8 ignore next -- without an LLM registry, delivery defers to projection. */
  if (llm === undefined) return
  const info = await llm.resolveModelInfo(provider, model, signal)
  if (info.inputModalities !== undefined && !info.inputModalities.includes('image')) {
    throw new SubagentError(
      `Model "${model}" does not support image input.`,
      'MODEL_DOES_NOT_SUPPORT_IMAGES',
    )
  }
}
