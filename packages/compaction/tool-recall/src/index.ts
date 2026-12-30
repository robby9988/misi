/**
 * Checkpoint recall and optional management of recorded context.
 *
 * @module @deepseek-ai/dsh-tool-recall
 */

import type { Context } from '@deepseek-ai/cordis'
import z from '@deepseek-ai/schemastery'
// Type-only: pulls in `compaction/*` SessionEventMap merges and `ctx.sessionQuery` / `ctx.tools` / `ctx.systemPrompt`.
import type {} from '@deepseek-ai/dsh-compaction'
import type {} from '@deepseek-ai/dsh-session-query'
import type {} from '@deepseek-ai/dsh-system-prompt'
import { defineTool } from '@deepseek-ai/dsh-tools'
import { resolveToolRecallConfig, type ResolvedToolRecallConfig, type ToolRecallConfig } from './config.ts'
import { RecallError } from './errors.ts'
import { registerContextTools } from './output/controls.ts'
import { registerReferences } from './input/references.ts'
import type { RecallErrorCode } from './errors.ts'
import { executeHistoryRead, executeHistorySearch } from './recall.ts'
import type { HistoryReadValue, HistorySearchHit, HistorySearchValue } from './recall.ts'

export { RecallError }
export type {
  HistoryReadValue,
  HistorySearchHit,
  HistorySearchValue,
  RecallErrorCode,
  ResolvedToolRecallConfig,
  ToolRecallConfig,
}

/** Cordis plugin identity. */
export const name = 'tool-recall'

/** Required services for tool registration, prompt placement, and asynchronous session reads. */
export const inject = ['tools', 'systemPrompt', 'sessionQuery', 'sessions']

/** Schemastery schema for recall tool budgets. */
export const Config: z<ToolRecallConfig> = z.object({
  manageContext: z.boolean().default(false),
  referenceThreshold: z.number().step(1).min(0),
  previewReadThreshold: z.number().step(1).min(0),
  maxReadChars: z.number().step(1).min(256),
  defaultSearchLimit: z.number().step(1).min(1),
  maxSearchLimit: z.number().step(1).min(1),
  snippetContextChars: z.number().step(1).min(20),
})

const TOOL_RECALL_PROMPT = [
  'Compacted history checkpoints end with a footer naming their checkpoint id (for example `[checkpoint c12: ...]` or `[state checkpoint c12: ...]`).',
  'Use `history_search` for case-insensitive literal lookup across all shadowed spans (including spans behind superseded state checkpoints).',
  'Use `history_read` with a checkpoint id and optional `offset` cursor to read the original conversation transcript verbatim.',
].join('\n')

const TOOL_RECALL_RETIREMENT =
  'The `history_read` and `history_search` tools are no longer available in this session; do not invoke them.'

const checkpointParam = {
  oneOf: [
    { type: 'string' as const, description: 'Checkpoint id such as "c12" or "12".' },
    { type: 'integer' as const, description: 'Sequence number of the owning compaction/summary event.' },
  ] as const,
} as const

/**
 * Register checkpoint recall and opt-in controls for recorded inputs and tool results.
 * @param ctx - Cordis context providing `tools`, `systemPrompt`, and `sessionQuery`.
 * @param config - optional read pagination and search snippet budgets.
 */
export function apply(ctx: Context, config: ToolRecallConfig = {}): void {
  const resolved = resolveToolRecallConfig(config)
  if (config.manageContext) {
    const { reader, search } = registerContextTools(ctx, resolved)
    registerReferences(ctx, resolved, config.referenceThreshold ?? 0, config.previewReadThreshold ?? 0, reader, search)
  }

  ctx.systemPrompt.section({
    name: 'tool:recall',
    order: ctx.systemPrompt.getSectionOrder('TOOL_RECALL'),
    interpolate: false,
    text: TOOL_RECALL_PROMPT,
    retirement: TOOL_RECALL_RETIREMENT,
  })

  ctx.tools.register(defineTool({
    name: 'history_read',
    discovery: {
      summary: 'Read the original conversation transcript by compaction checkpoint ID.',
      action: ['查看', '回看', '读取原文', 'read', 'show'],
      object: ['检查点', '压缩记录', 'checkpoint'],
      outcome: ['原文', '对话记录', 'transcript'],
      task: {
        requires: 'A checkpoint in this conversation. Its footer also gives the ID.',
        inputs: { checkpoint: 'conversation:checkpoint' },
        result: 'One page of the original transcript with a continuation offset when more remains.',
      },
    },
    description: 'Read the original shadowed conversation transcript for one compacted checkpoint id, paginated by character budget.',
    parameters: {
      checkpoint: { ...checkpointParam, required: true, description: 'Checkpoint id from a checkpoint footer.' },
      offset: { type: 'integer', description: 'Character offset into the rendered transcript. Defaults to 0.' },
      limitChars: { type: 'integer', description: 'Maximum characters to return, clamped to configured maxReadChars.' },
    },
    output: {
      schema: {
        type: 'object',
        additionalProperties: false,
        properties: {
          checkpoint: { type: 'string', required: true },
          range: {
            type: 'object',
            additionalProperties: false,
            required: true,
            properties: {
              start: { type: 'integer', required: true },
              end: { type: 'integer', required: true },
            },
          },
          totalChars: { type: 'integer', required: true },
          offset: { type: 'integer', required: true },
          nextOffset: { oneOf: [{ type: 'integer' }, { type: 'null' }], required: true },
          truncated: { type: 'boolean', required: true },
          transcript: { type: 'string', required: true },
        },
      },
      render: (_args, value) => [{ type: 'text', text: JSON.stringify(value) }],
    },
    isConcurrencySafe: () => true,
    execute: (args, exec) => executeHistoryRead(ctx, resolved, args, exec),
    presentCall: args => ({ card: 'generic', title: 'Read checkpoint history', kind: 'read', rawInput: args }),
  }), 'tool-recall:tool:history_read')

  ctx.tools.register(defineTool({
    name: 'history_search',
    discovery: {
      summary: 'Find literal text in compacted spans of this conversation. Returns matching excerpts.',
      action: ['搜索', '查找', '检索', 'search', 'find'],
      object: ['历史对话', '会话', '聊天记录', '历史消息', '压缩', 'conversation', 'history', 'chat'],
      outcome: ['匹配片段', 'matches'],
      task: {
        requires: 'A nonempty literal query. Coverage is limited to compacted spans of this conversation.',
        result: 'Matching snippets with checkpoint IDs, or no matches.',
        provides: ['conversation:checkpoint'],
      },
    },
    description: 'Search shadowed conversation spans across all committed checkpoints using case-insensitive literal matching.',
    parameters: {
      query: { type: 'string', required: true, description: 'Non-empty literal text to search for (case-insensitive).' },
      checkpoint: { ...checkpointParam, description: 'Optional checkpoint id to restrict the scan to one shadowed span.' },
      limit: { type: 'integer', description: 'Maximum hits to return, clamped to configured maxSearchLimit.' },
    },
    output: {
      schema: {
        type: 'object',
        additionalProperties: false,
        properties: {
          query: { type: 'string', required: true },
          scannedCheckpoints: { type: 'integer', required: true },
          scannedEvents: { type: 'integer', required: true },
          matched: { type: 'integer', required: true },
          truncated: { type: 'boolean', required: true },
          hits: {
            type: 'array',
            required: true,
            items: {
              type: 'object',
              additionalProperties: false,
              properties: {
                checkpoint: { type: 'string', required: true },
                seq: { type: 'integer', required: true },
                role: { type: 'string', enum: ['user', 'assistant', 'tool'], required: true },
                snippet: { type: 'string', required: true },
              },
            },
          },
          hint: { type: 'string' },
        },
      },
      render: (_args, value) => [{ type: 'text', text: JSON.stringify(value) }],
    },
    isConcurrencySafe: () => true,
    execute: (args, exec) => executeHistorySearch(ctx, resolved, args, exec),
    presentCall: args => ({ card: 'generic', title: 'Search checkpoint history', kind: 'read', rawInput: args }),
  }), 'tool-recall:tool:history_search')
}
