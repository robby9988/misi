/** Cold restoration decisions over a leased child session observation. */

import type { AgentOptions, ModelSelection } from '@deepseek-ai/dsh-agent'
import type { SessionId } from '@deepseek-ai/dsh-session'
import type { SessionObservation } from '@deepseek-ai/dsh-session-query'
import type { ChildComposition } from './child-agent.ts'
import { foldSubagentDescriptor, type ContinuableSubagentDescriptorData } from './descriptor.ts'
import { SubagentError } from './error.ts'
import { restorationOptions } from './model-selection.ts'

/**
 * Read only the child's own delegation history before checking creation ancestry.
 * @param childId - Requested child identity for diagnostic messages.
 * @param source - Leased child session.
 * @returns The child's supported continuation descriptor.
 */
export function continuationDescriptor(childId: SessionId, source: SessionObservation): ContinuableSubagentDescriptorData {
  const ownEvents = source.events.slice(source.inheritedEventCount)
  let descriptor: ReturnType<typeof foldSubagentDescriptor>
  try {
    descriptor = foldSubagentDescriptor(ownEvents)
  } catch (error: unknown) {
    throw new SubagentError(
      `subagent "${childId}" has a corrupt continuation descriptor and cannot be resumed; choose a different target`,
      'NOT_RESUMABLE',
      { cause: error },
    )
  }
  if (descriptor === undefined || descriptor.mode !== 'continuable') {
    throw new SubagentError(
      `subagent "${childId}" has no supported continuation state and cannot be resumed; choose a different target`,
      'NOT_RESUMABLE',
    )
  }
  return descriptor
}

/**
 * Select model options after ancestry validation. A maintenance release would discard pending work.
 * @param childId - Requested child identity for diagnostic messages.
 * @param source - Leased child session.
 * @param descriptor - Child-owned continuation record.
 * @param maintenanceSelection - Model to persist during a maintenance-only activation.
 * @returns Options for the restored Agent.
 */
export function continuationOptions(
  childId: SessionId,
  source: SessionObservation,
  descriptor: ContinuableSubagentDescriptorData,
  maintenanceSelection?: ModelSelection,
): AgentOptions {
  const pending = source.projections?.values.inbox
  if (maintenanceSelection !== undefined && pending !== undefined
    && pending['next-turn'].length + pending['next-step'].length > 0) {
    throw new SubagentError(
      `subagent "${childId}" has pending input; continue it before changing its model`,
      'CONTINUATION_UNAVAILABLE',
    )
  }
  return restorationOptions(descriptor, source.projections?.values.modelSelection?.next, maintenanceSelection)
}

/**
 * Restore the selected preset and any historical child overrides.
 * @param childId - Requested child identity for diagnostic messages.
 * @param source - Leased child session.
 * @param descriptor - Child-owned continuation record.
 * @returns Composition for local activation.
 */
export function continuationComposition(
  childId: SessionId,
  source: SessionObservation,
  descriptor: ContinuableSubagentDescriptorData,
): ChildComposition {
  const projectedPreset = source.projections?.values.agentPreset
  if (projectedPreset === undefined && source.events.some(event => event.type === 'agent-preset/selected')) {
    throw new SubagentError(`subagent "${childId}" has no agent preset projection for restoration`, 'NOT_RESUMABLE')
  }
  const agentPreset = projectedPreset ?? source.header.agentPreset
  return {
    agentPreset: agentPreset ?? undefined,
    persona: descriptor.persona,
    toolFilter: descriptor.toolFilter,
  }
}
