/** Static memory guidance and frozen session context for accepted model requests. */

import type { Context } from '@deepseek-ai/cordis'
import { createUserMessage } from '@deepseek-ai/dsh-llm/message'
import type { Session } from '@deepseek-ai/dsh-session'
import type { ProjectionHandle } from '@deepseek-ai/dsh-session-projection'
import type { MemoryBaselineProjectionState } from '../projection.ts'

const STATIC_GUIDANCE = [
  'Persistent memory tools are available: `memory_search`, `memory_read`, `memory_write`, and `memory_delete`.',
  'Frozen baseline memory entries may appear once at session start or after compaction; treat `[stale: ...]` entries as unverified and check the underlying files before relying on them.',
  'Use `memory_write` only for durable cross-session facts (user preferences, explicit corrections, stable project conventions, external references). Do not store transient errors, ports, session ids, or temporary progress notes.',
].join('\n')

/**
 * Mount the memory tool instructions independently of baseline injection.
 * @param ctx - context owning the system prompt section.
 */
export function registerMemoryGuidance(ctx: Context): void {
  ctx.systemPrompt.section({
    name: 'tool:memory',
    order: ctx.systemPrompt.getSectionOrder('TOOL_MEMORY'),
    interpolate: false,
    text: STATIC_GUIDANCE,
    retirement: 'Persistent memory tools are no longer available in this session.',
  })
}

/**
 * Prepend a frozen index when the session projection requests a baseline.
 * @param ctx - plugin context with memory and working directory access.
 * @param projection - shared record of baselines and compaction.
 * @param injectBaseline - whether to include the index.
 * @param readMemoryVersion - invalidates empty checks after a memory mutation.
 */
export function registerMemoryBaseline(
  ctx: Context,
  projection: ProjectionHandle<MemoryBaselineProjectionState>,
  injectBaseline: boolean,
  readMemoryVersion: () => number,
): void {
  const checkedBaselines = new WeakMap<Session, { compactionSeq: number; memoryVersion: number }>()
  ctx.on('agent/pre-step', async ({ agent, signal }, next) => {
    const decision = await next()
    if (!injectBaseline || decision.kind === 'reject') return decision
    const state = projection.stateOf(agent.session)
    if (!state.needsBaseline) return decision
    const memoryVersion = readMemoryVersion()
    const prevCheck = checkedBaselines.get(agent.session)
    if (
      prevCheck !== undefined
      && prevCheck.compactionSeq === state.lastCompactionSeq
      && prevCheck.memoryVersion === memoryVersion
    ) {
      return decision
    }
    const cwd = await ctx.workingDirectory.ensure(agent, signal)
    const snapshot = await ctx.memory.buildBaseline(cwd, signal)
    if (snapshot.text.length === 0) {
      checkedBaselines.set(agent.session, {
        compactionSeq: state.lastCompactionSeq,
        memoryVersion: readMemoryVersion(),
      })
      return decision
    }
    const reminder = createUserMessage({
      content: [{
        type: 'text',
        text: [
          '<system-reminder>',
          'The following persistent memory index is a frozen session baseline. Verify any entry marked `[stale: ...]` before acting on it. Use `memory_search`/`memory_read` for details and `memory_write`/`memory_delete` to update.',
          '',
          snapshot.text,
          '</system-reminder>',
        ].join('\n'),
      }],
      source: {
        kind: 'memory-baseline',
        form: 'instructions',
        baseline: true,
        workspaceKey: snapshot.workspaceKey,
        digest: snapshot.digest,
        entryCount: snapshot.userEntryIds.length + snapshot.projectEntryIds.length,
      },
    })
    return {
      ...decision,
      messages: [reminder, ...decision.messages],
    }
  })
}
