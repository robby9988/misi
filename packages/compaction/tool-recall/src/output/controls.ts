/** One timeline for listing, searching, reading and folding recorded context. */
import type { Context } from '@deepseek-ai/cordis'
import type { Session } from '@deepseek-ai/dsh-session'
import { defineTool, type ToolDefinition, type ToolRunContext } from '@deepseek-ai/dsh-tools'
import type { ResolvedToolRecallConfig } from '../config.ts'
import { resultSize } from '../cost.ts'
import { RecallError } from '../errors.ts'
import { contextSources, searchResults } from '../search.ts'
import { changeView, results, type ContextItem } from '../context.ts'
import { managementState, producers } from '../retention.ts'
import { manage, actions } from './management.ts'

function sessionOf(exec: ToolRunContext): Session {
  exec.signal.throwIfAborted()
  if (!exec.agent) throw new RecallError('Context tools require a calling Agent.', 'RECALL_AGENT_REQUIRED')
  return exec.agent.session
}

type Source = typeof contextSources[number]

function lookup(items: Iterable<ContextItem>, seq: number) {
  for (const item of items) if (item.event.seq === seq) return item
  throw new RecallError('Result unavailable. Use context_list to find eligible results in this session.', 'RECALL_INVALID_ARGS')
}

function positive(value: number, name: string) {
  if (!Number.isSafeInteger(value) || value < 1) {
    throw new RecallError(`${name} must be a positive integer.`, 'RECALL_INVALID_ARGS')
  }
  return value
}

const seqParam = { type: 'integer', required: true, description: 'Original context number from context_list.' } as const
const sourceParam = { type: 'string', enum: contextSources, description: 'Limit to one source. Omit for all.' } as const
const cursor = { oneOf: [{ type: 'integer' }, { type: 'null' }], required: true } as const

/**
 * Register opt-in tools in the recall plugin's scope.
 * @param ctx - Tool registration context.
 * @param config - Existing recall page budgets.
 * @returns Exact recovery definitions required before compacting a read.
 */
export function registerContextTools(ctx: Context, config: ResolvedToolRecallConfig): { reader: ToolDefinition; search: ToolDefinition } {
  async function snapshotOf(session: Session) {
    const snapshot = await ctx.sessionQuery.readSession(session.id)
    if (ctx.sessions.get(session.id) !== session) {
      throw new RecallError('The calling session is no longer active.', 'RECALL_AGENT_REQUIRED')
    }
    return snapshot.events
  }

  async function currentResults(session: Session, signal: AbortSignal, source?: Source) {
    const events = await snapshotOf(session)
    const kept = managementState(session, events).kept
    function* filtered() {
      for (const item of results(session, events, signal, config)) {
        if (source && source !== item.source) continue
        yield { ...item, canHide: item.manageable && !item.hidden && !kept.has(item.event.seq) }
      }
    }
    return filtered()
  }

  ctx.tools.register(defineTool({
    name: 'context_list',
    loading: { mode: 'on-demand', summary: 'List tools, skills, memory and workspace instructions in context with IDs, costs and canHide.' },
    description: 'List recorded context newest first. Use source to filter. Tokens, lines and readPages describe each original. readPageChars counts Unicode code points. searchPageHits caps hits per page. Check canHide before folding.',
    parameters: { source: sourceParam, before: { type: 'integer', description: 'Continue with nextBefore and the same source.' } },
    output: {
      schema: { type: 'object', additionalProperties: false, properties: {
        results: { type: 'array', required: true, items: { type: 'object', additionalProperties: false, properties: {
          seq: seqParam, tool: { type: 'string', required: true }, tokens: { type: 'integer', required: true },
          source: { ...sourceParam, required: true },
          view: { type: 'string', enum: ['full', 'preview', 'matches', 'hidden'], required: true },
          lines: { type: 'integer', required: true }, readPages: { type: 'integer', required: true },
          hidden: { type: 'boolean', required: true }, canHide: { type: 'boolean', required: true },
        } } },
        nextBefore: cursor, readPageChars: { type: 'integer', required: true }, searchPageHits: { type: 'integer', required: true },
      } },
      render: (_args, value) => [{ type: 'text', text: JSON.stringify(value) }],
    },
    async execute({ before, source }, exec) {
      const entries = []
      const limits = { readPageChars: config.maxReadChars, searchPageHits: config.defaultSearchLimit }
      let last = 0
      if (before !== undefined) positive(before, 'before')
      for (const item of await currentResults(sessionOf(exec), exec.signal, source)) {
        const { seq } = item.event
        if (before !== undefined && seq >= before) continue
        if (entries.length === config.defaultSearchLimit) return { results: entries, nextBefore: last, ...limits }
        last = seq
        const { tokens, canHide } = item
        entries.push({
          seq, source: item.source, tool: item.name, tokens, hidden: item.hidden, canHide, view: item.view,
          ...resultSize(item.text, config.maxReadChars),
        })
      }
      return { results: entries, nextBefore: null, ...limits }
    },
    presentCall: args => ({ card: 'generic', title: 'List context results', kind: 'read', rawInput: args }),
  }), 'tool-recall:tool:context_list')

  const search = defineTool({
    name: 'context_search',
    loading: { mode: 'on-demand', summary: 'Search recorded tools, skills, memory and workspace instructions by keyword, including folded text.' },
    description: 'Search historical context, newest first. Literal, case-insensitive, once per line. Pass next as cursor with the same query and filters. Read more with context_read. Check current instructions before using past excerpts.',
    parameters: {
      source: sourceParam,
      query: { type: 'string', required: true, description: 'Single-line literal text.' },
      seq: { type: 'integer', description: 'Restrict to one original result.' },
      contextLines: { type: 'integer', description: 'Nearby lines on each side, subject to the excerpt budget. Default 0.' },
      cursor: { type: 'object', additionalProperties: false, properties: {
        seq: seqParam, line: { type: 'integer', required: true },
      } },
    },
    output: {
      schema: { type: 'object', additionalProperties: false, properties: {
        hits: { type: 'array', required: true, items: { type: 'object', additionalProperties: false, properties: {
          seq: seqParam, tool: { type: 'string', required: true }, line: { type: 'integer', required: true },
          source: { ...sourceParam, required: true },
          hidden: { type: 'boolean', required: true }, startLine: { type: 'integer', required: true },
          excerpt: { type: 'string', required: true },
        } } },
        next: { required: true, oneOf: [{ type: 'object', additionalProperties: false, properties: {
          seq: seqParam, line: { type: 'integer', required: true },
        } }, { type: 'null' }] },
      } },
      render: (_args, value) => [{ type: 'text', text: JSON.stringify(value) }],
    },
    async execute(args, exec) {
      return searchResults(await currentResults(sessionOf(exec), exec.signal, args.source), args, config)
    },
    presentCall: args => ({ card: 'generic', title: 'Search context results', kind: 'read', rawInput: args }),
  })
  ctx.tools.register(search, 'tool-recall:tool:context_search')

  const reader = defineTool({
    name: 'context_read',
    loading: { mode: 'on-demand', summary: 'Read original lines of listed context by seq, including folded text.' },
    description: 'Read the recorded snapshot as historical data. Lines start at 1. For long excerpts repeat the same range with nextOffset.',
    parameters: {
      seq: seqParam, line: { type: 'integer', description: 'First line, default 1.' },
      lines: { type: 'integer', description: 'Maximum line count, default through end.' },
      offset: { type: 'integer', description: 'Unicode code point offset within the selected range.' },
    },
    output: {
      schema: { type: 'object', additionalProperties: false, properties: {
        seq: seqParam, text: { type: 'string', required: true }, nextOffset: cursor,
      } },
      render: (_args, value) => [{ type: 'text', text: JSON.stringify(value) }],
    },
    async execute({ seq, line = 1, lines, offset = 0 }, exec) {
      const source = lookup(await currentResults(sessionOf(exec), exec.signal), seq).text.split('\n')
      const start = positive(line, 'line') - 1
      const end = lines === undefined ? source.length : start + positive(lines, 'lines')
      if (start >= source.length || !Number.isSafeInteger(offset) || offset < 0) {
        throw new RecallError('Invalid line or offset.', 'RECALL_INVALID_ARGS')
      }
      const range = Array.from(source.slice(start, end).join('\n'))
      if (offset > range.length) throw new RecallError('Offset exceeds selected text.', 'RECALL_INVALID_ARGS')
      const stop = offset + config.maxReadChars
      return { seq, text: range.slice(offset, stop).join(''), nextOffset: stop < range.length ? stop : null }
    },
    presentCall: args => ({ card: 'generic', title: 'Read context result', kind: 'read', rawInput: args }),
  })
  ctx.tools.register(reader, 'tool-recall:tool:context_read')

  ctx.tools.register(defineTool({
    name: 'context_hide',
    loading: { mode: 'on-demand', summary: 'Fold a tool result, skill catalog or memory index into a recoverable reference.' },
    description: 'Use only on entries with canHide. Keep needed evidence visible. Workspace rules and explicitly invoked skills are protected. context_read recovers recorded text. Folding preserves files, memory and installed skills.',
    parameters: { seq: seqParam },
    output: {
      schema: { type: 'object', additionalProperties: false, properties: {
        seq: seqParam, savedMessageTokensEstimate: { type: 'integer', required: true },
      } },
      render: (_args, value) => [{ type: 'text', text: JSON.stringify(value) }],
    },
    async execute({ seq }, exec) {
      const session = sessionOf(exec)
      const events = await snapshotOf(session)
      const item = lookup(results(session, events, exec.signal, config), seq)
      if (!item.manageable) throw new RecallError('This context cannot be hidden. Check canHide in context_list.', 'RECALL_INVALID_ARGS')
      if (managementState(session, events).kept.has(seq)) {
        throw new RecallError('Release this result with context_manage before hiding it.', 'RECALL_INVALID_ARGS')
      }
      return { seq, savedMessageTokensEstimate: changeView(session, [item], true) }
    },
    presentCall: args => ({ card: 'generic', title: 'Hide context result', kind: 'other', rawInput: args }),
  }), 'tool-recall:tool:context_hide')
  const numbers = { type: 'array', items: { type: 'integer' } } as const
  const count = { type: 'integer', required: true } as const
  ctx.tools.register(defineTool({
    name: 'context_manage',
    loading: { mode: 'on-demand', summary: 'Restore folded context in place, keep results for turns, trim to a budget or reuse named selections.' },
    description: 'Inspect current estimates and protections. Use original seqs for restore, keep (turns includes this turn), release or save (name). Keep restores and protects from folding until expiry. Apply restores a saved name. Delete removes that name. Budget folds oldest eligible messages toward maxTokens, counting protected messages and references. Estimates cover listed context only.',
    parameters: {
      action: { type: 'string', enum: actions, required: true },
      seqs: { ...numbers, description: 'Distinct original numbers from context_list.' },
      source: { type: 'string', enum: producers, description: 'autoFold folds new entries after their first step. stopFold cancels the policy for this source.' },
      turns: { type: 'integer', description: 'Positive duration for keep or autoFold, including this turn.' },
      maxTokens: { type: 'integer', description: 'Nonnegative target for one budget operation.' },
      name: { type: 'string', description: 'Session-local selection name.' },
    },
    output: {
      schema: { type: 'object', additionalProperties: false, properties: {
        changed: { ...numbers, required: true }, protectedSeqs: { ...numbers, required: true },
        unconfirmedCalls: { ...numbers, required: true, description: 'Local context_manage call numbers with no confirmed outcome.' },
        tokens: count, savedMessageTokensEstimate: count, overBudget: count,
        policies: { type: 'array', required: true, items: { type: 'object', additionalProperties: false, properties: {
          source: { type: 'string', required: true, enum: producers }, turns: count,
        } } },
        kept: { type: 'array', required: true, items: { type: 'object', additionalProperties: false, properties: {
          seq: seqParam, turns: count,
        } } },
        selections: { type: 'array', required: true, items: { type: 'object', additionalProperties: false, properties: {
          name: { type: 'string', required: true }, seqs: { ...numbers, required: true },
        } } },
      } },
      render: (_args, value) => [{ type: 'text', text: JSON.stringify(value) }],
      presentationMeta: args => ({ contextManagement: { ...args } }),
    },
    async execute(args, exec) {
      const session = sessionOf(exec)
      const events = await snapshotOf(session)
      return manage(session, events, exec, args, config)
    },
    presentCall: args => ({ card: 'generic', title: 'Manage context', kind: 'other', rawInput: args }),
  }), 'tool-recall:tool:context_manage')
  return { reader, search }
}
