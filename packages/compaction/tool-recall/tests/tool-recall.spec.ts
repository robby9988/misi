import { describe, expect, it } from 'vitest'
import { Context } from '@deepseek-ai/cordis'
import { brandString } from '@deepseek-ai/dsh-brand'
import { agentEvents, type Agent } from '@deepseek-ai/dsh-agent'
import { ToolStep } from '@deepseek-ai/dsh-tools/pipeline'
import {
  compactCheckpointSource,
  formatCheckpointFooter,
} from '@deepseek-ai/dsh-compaction'
import type { CompactionId } from '@deepseek-ai/dsh-compaction/types'
import {
  createAssistantMessage,
  createSystemMessage,
  createToolResultMessage,
  createUserMessage,
  type ContentBlock,
  type MessageSource,
  type ToolCallId,
} from '@deepseek-ai/dsh-llm'
import SessionStore, { interruptedTurnClosers, SessionSeq, type Session, type SessionEvent, type SessionId } from '@deepseek-ai/dsh-session'
import SessionProjectionRegistry from '@deepseek-ai/dsh-session-projection'
import SessionQuerySqlite from '@deepseek-ai/dsh-session-query-sqlite'
import SystemPrompt from '@deepseek-ai/dsh-system-prompt'
import ToolsService, { type ToolRunContext } from '@deepseek-ai/dsh-tools'
import * as nativeToolRegistry from '@deepseek-ai/dsh-tool-registry-native'
import * as toolRecall from '@deepseek-ai/dsh-tool-recall'
import { RecallError } from '@deepseek-ai/dsh-tool-recall'
import { resolveToolRecallConfig } from '@deepseek-ai/dsh-tool-recall/src/config.ts'
import { previewText, replaceResult } from '@deepseek-ai/dsh-tool-recall/src/context.ts'
import { resultSize } from '@deepseek-ai/dsh-tool-recall/src/cost.ts'
import { parseCheckpointSeq } from '@deepseek-ai/dsh-tool-recall/src/recall.ts'
import { estimateMessage } from '@deepseek-ai/dsh-token-meter/estimate'

type AttachmentId = Extract<ContentBlock, { type: 'image' }>['attachment']['attachmentId']
type MemoryWorkspaceKey = Extract<MessageSource, { kind: 'memory-baseline' }>['workspaceKey']

function createHarness(config: toolRecall.ToolRecallConfig = {}) {
  const ctx = new Context()
  new SessionStore(ctx)
  new SessionProjectionRegistry(ctx)
  new SystemPrompt(ctx, {})
  new ToolsService(ctx)
  const nativeFiber = ctx.plugin(nativeToolRegistry)
  const sqFiber = ctx.plugin(SessionQuerySqlite, { path: ':memory:', openAt: 'never' })
  const recallFiber = ctx.plugin(toolRecall, config)
  return { ctx, ready: Promise.all([nativeFiber, sqFiber, recallFiber]), recallFiber }
}

function execContext(session?: Session): ToolRunContext {
  return {
    callId: brandString<ToolCallId>('recall-call'),
    signal: new AbortController().signal,
    ...session === undefined ? {} : { agent: { session } as Agent },
  } as ToolRunContext
}

function seedTwoHopSession(ctx: Context): {
  session: Session
  stateSummarySeq: SessionSeq
  stubSummarySeq: SessionSeq
  orphanStartSeq: SessionSeq
  userSeq: SessionSeq
} {
  const session = ctx.sessions.create(brandString<SessionId>('recall-two-hop'))
  session.append('turn/start', { turn: 1 })
  const sys = session.append('system/message', {
    turn: 1,
    step: 1,
    message: createSystemMessage('hidden system instruction NEEDLE_SYS'),
  }, { surfaceOp: 'append' })
  const user1 = session.append('user/message', createUserMessage({
    content: [
      { type: 'text', text: '' },
      {
        type: 'image',
        attachment: {
          attachmentId: brandString<AttachmentId>('sha256:' + 'c'.repeat(64)),
          mediaType: 'image/png',
          bytes: 1,
          width: 1,
          height: 1,
        },
      },
      { type: 'text', text: `prefix ${'x'.repeat(20)}\u{1F600}SNIPPET_TARGET\u{1F600}${'y'.repeat(20)} suffix Investigate RARE_TOKEN_IN_STATE and emoji \u{1F600} end.` },
    ],
    source: { kind: 'user' },
  }), { surfaceOp: 'append' })
  const assistant1 = session.append('assistant/message', {
    turn: 1,
    step: 1,
    stream: [],
    message: createAssistantMessage({
      content: [
        { type: 'reasoning', text: 'hidden reasoning NEEDLE_REASONING' },
        { type: 'tool-call', id: brandString<ToolCallId>('c1'), name: 'read_file', arguments: '{"path":"alpha.ts"}' },
      ],
      source: { provider: 'mock', model: 'm' },
    }),
  }, { surfaceOp: 'append' })
  const tool1 = session.append('tool/result', {
    turn: 1,
    step: 1,
    message: createToolResultMessage({
      callId: brandString<ToolCallId>('c1'),
      content: [{ type: 'text', text: 'Tool output containing SECOND_MATCH and trailing details.' }],
      isError: false,
    }),
  }, { surfaceOp: 'append' })

  const cmp1 = brandString<CompactionId>('cmp-1')
  const start1 = session.append('compaction/start', { compactionId: cmp1, turn: 1 })
  const stateSummary = session.append('compaction/summary', {
    compactionId: cmp1,
    summary: [{ type: 'text', text: 'State summary 1' }],
    shadowedRange: { start: user1.seq, end: tool1.seq },
    shadowedSeqs: [user1.seq, assistant1.seq, tool1.seq],
    shadowedTokenCount: 50,
    provider: 'mock',
    model: 'm',
  })
  const stateFooter = formatCheckpointFooter('state', stateSummary.seq, { start: user1.seq, end: tool1.seq })
  const stateMsg = session.append('user/message', createUserMessage({
    content: [{ type: 'text', text: `Working memory from turn 1\n${stateFooter}` }],
    source: compactCheckpointSource(cmp1),
  }), {
    surfaceOp: { op: 'replace', startSeq: user1.seq, endSeq: tool1.seq },
    sourceEventSeqs: [start1.seq, stateSummary.seq, user1.seq, assistant1.seq, tool1.seq],
  })
  session.append('compaction/end', { compactionId: cmp1, turn: 1 })

  // Second pass folds stateMsg into a stub without a tombstone.
  const user2 = session.append('user/message', createUserMessage({
    content: [{ type: 'text', text: 'Follow-up turn message with STUB_ANCHOR' }],
    source: { kind: 'user' },
  }), { surfaceOp: 'append' })
  const cmp2 = brandString<CompactionId>('cmp-2')
  const start2 = session.append('compaction/start', { compactionId: cmp2, turn: 1 })
  const stubSummary = session.append('compaction/summary', {
    compactionId: cmp2,
    summary: [{ type: 'text', text: 'Stub summary' }],
    shadowedRange: { start: stateMsg.seq, end: user2.seq },
    shadowedSeqs: [stateMsg.seq, user2.seq],
    shadowedTokenCount: 40,
    provider: 'mock',
    model: 'm',
  })
  const stubFooter = formatCheckpointFooter('stub', stubSummary.seq, { start: stateMsg.seq, end: user2.seq })
  session.append('user/message', createUserMessage({
    content: [{ type: 'text', text: `Turn 1 folded.\nKeywords: STUB_ANCHOR\n${stubFooter}` }],
    source: compactCheckpointSource(cmp2),
  }), {
    surfaceOp: { op: 'replace', startSeq: stateMsg.seq, endSeq: user2.seq },
    sourceEventSeqs: [start2.seq, stubSummary.seq, stateMsg.seq, user2.seq],
  })
  session.append('compaction/end', { compactionId: cmp2, turn: 1 })

  // Add an orphaned compaction/start to verify rejection.
  const orphanStart = session.append('compaction/start', {
    compactionId: brandString<CompactionId>('cmp-orphan'),
    turn: 1,
  })
  expect(sys.seq).toBeGreaterThanOrEqual(0)
  return {
    session,
    stateSummarySeq: stateSummary.seq,
    stubSummarySeq: stubSummary.seq,
    orphanStartSeq: orphanStart.seq,
    userSeq: user1.seq,
  }
}

describe('tool-recall config and parsing', () => {
  it('keeps result management opt-in', async () => {
    const { ctx, ready } = createHarness()
    try {
      await ready
      expect(ctx.tools.get('context_list')).toBeUndefined()
      expect(ctx.tools.get('context_search')).toBeUndefined()
      expect(ctx.tools.get('context_hide')).toBeUndefined()
      expect(ctx.tools.get('context_manage')).toBeUndefined()
      expect(ctx.tools.get('context_read')).toBeUndefined()
    } finally {
      await ctx.fiber.dispose()
    }
  })

  it('keeps a read intact if the captured loader cannot supply both recovery tools', async () => {
    const { ctx, ready } = createHarness({ manageContext: true, previewReadThreshold: 1000 })
    try {
      await ready
      const session = ctx.sessions.create()
      const agent = { ctx, session } as Agent
      const position = { turn: 1, step: 1 }
      session.append('turn/start', { turn: 1 })
      session.append('step/start', position)
      const callId = brandString<ToolCallId>('read-file')
      const call = session.append('tool/call', { ...position, callId, name: 'read', arguments: '{}' })
      const message = createToolResultMessage({ callId, content: [{ type: 'text', text: 'x'.repeat(2400) }], isError: false })
      session.append('tool/result', { ...position, message }, { surfaceOp: 'append', sourceEventSeqs: [call.seq] })
      session.append('step/end', position)
      const reader = ctx.tools.get('context_read', agent)!
      const loader = { ...reader, name: 'load_tools', loadingCatalog: { entries: [reader], release: false } }
      ctx.tools.register(loader)
      const toolStep = ToolStep.capture({ getAll: () => [loader] }, agent)
      const seq = session.seq
      await agentEvents(ctx, agent).waterfall('agent/pre-step', {
        messages: [], turn: 1, step: 2, signal: new AbortController().signal,
        modelSelection: { provider: 'mock', model: 'm' }, toolStep,
      }, () => Promise.resolve({ kind: 'enter' as const, messages: [] }))
      expect(session.seq).toBe(seq)
    } finally {
      await ctx.fiber.dispose()
    }
  })

  it('counts code points, line separators and the first page of an empty result', () => {
    expect(resultSize('', 4)).toEqual({ lines: 1, readPages: 1 })
    expect(resultSize('🦊\n界\n', 4)).toEqual({ lines: 3, readPages: 1 })
    expect(resultSize('🦊\n界\n🦊', 4)).toEqual({ lines: 3, readPages: 2 })
    expect(resultSize('a\r\n\n', 4)).toEqual({ lines: 3, readPages: 1 })
  })

  it('lists original read sizes through previews and query matches and recovers legacy previews after replay', async () => {
    const { ctx, ready } = createHarness({ manageContext: true, previewReadThreshold: 1000, maxReadChars: 256, defaultSearchLimit: 3 })
    try {
      await ready
      const session = ctx.sessions.create()
      const agent = { ctx, session } as Agent
      const position = { turn: 1, step: 1 }
      session.append('turn/start', { turn: 1 })
      session.append('step/start', position)
      const head = 'a'.repeat(384)
      const tail = 'z'.repeat(192)
      const text = ['<path>deploy.log</path>', '<type>file</type>', '<content>', '1: ' + head,
        '2: ' + '🦊'.repeat(600), '3: target', '4: ' + tail, '', '(End of file - total 4 lines)', '</content>'].join('\n')
      function read(id: string, query = false) {
        const callId = brandString<ToolCallId>(id)
        const call = session.append('tool/call', { ...position, callId, name: 'read', arguments: '{}' })
        const message = createToolResultMessage({ callId, content: [{ type: 'text', text }], isError: false })
        const meta = query ? { readQuery: 'target', contextLines: 0, offset: 1, totalLines: 4 } : undefined
        return session.append('tool/result', { ...position, message, ...meta && { meta } }, {
          surfaceOp: 'append', sourceEventSeqs: [call.seq],
        })
      }
      const forged = read('forged')
      const saved = read('saved')
      const legacy = read('legacy')
      const preview = read('preview')
      const matches = read('matches', true)
      session.append('step/end', position)
      const savedHint = ` Estimated ${estimateMessage(saved.data.message)} tokens. Read 3 pages at 512 code points, search up to 5 hits/page.`
      replaceResult(session, saved, previewText(saved.seq, text, savedHint))
      replaceResult(session, forged, previewText(forged.seq, text, savedHint.replace('3 pages', '4 pages')))
      const points = Array.from(text)
      const oldHeader = `[Read preview #${legacy.seq}: 10 result lines. Load context_search for keywords or context_read for lines via load_tools if needed. Use seq ${legacy.seq}.]\n`
      replaceResult(session, legacy, oldHeader + points.slice(0, 384).join('') + '\n[… omitted …]\n' + points.slice(-192).join(''))
      const reader = ctx.tools.get('context_read', agent)!
      const search = ctx.tools.get('context_search', agent)!
      const toolStep = ToolStep.capture({ getAll: () => [reader, search] }, agent)
      await agentEvents(ctx, agent).waterfall('agent/pre-step', {
        messages: [], turn: 1, step: 2, signal: new AbortController().signal,
        modelSelection: { provider: 'mock', model: 'm' }, toolStep,
      }, () => Promise.resolve({ kind: 'enter' as const, messages: [] }))
      const { events } = await ctx.sessionQuery.readSession(session.id)
      const current = events.find(event => event.type === 'tool/result' && event.sourceEventSeqs?.[0] === preview.seq)
      const block = current?.type === 'tool/result' ? current.data.message.content[0] : undefined
      expect(block?.type === 'text' && block.text).toContain('Read 6 pages at 256 code points, search up to 3 hits/page.')
      const replay = ctx.sessions.create(undefined, { seed: events })
      const list = ctx.tools.get('context_list')!
      const item = { source: 'tool', tool: 'read', hidden: true, canHide: false, lines: 10, readPages: 6 }
      expect(await list.execute({}, execContext(replay))).toEqual({
        results: [
          { ...item, seq: matches.seq, tokens: estimateMessage(matches.data.message), view: 'matches' },
          { ...item, seq: preview.seq, tokens: estimateMessage(preview.data.message), view: 'preview' },
          { ...item, seq: legacy.seq, tokens: estimateMessage(legacy.data.message), view: 'preview' },
        ],
        readPageChars: 256, searchPageHits: 3, nextBefore: legacy.seq,
      })
      expect(await list.execute({ before: legacy.seq }, execContext(replay))).toEqual({
        results: [{ ...item, seq: saved.seq, tokens: estimateMessage(saved.data.message), view: 'preview' }],
        readPageChars: 256, searchPageHits: 3, nextBefore: null,
      })
      await expect(reader.execute({ seq: forged.seq }, execContext(replay))).rejects.toThrow(RecallError)
      const manage = ctx.tools.get('context_manage')!
      const restore = (seqs: number[]) => manage.execute({ action: 'restore', seqs }, execContext(replay))
      await expect(restore([saved.seq, forged.seq])).rejects.toThrow(RecallError)
      expect(await restore([matches.seq, saved.seq])).toMatchObject({ changed: [matches.seq, saved.seq] })
      expect(await restore([matches.seq, saved.seq])).toMatchObject({ changed: [] })
      for (const { seq } of [saved, legacy, preview, matches]) {
        expect(await reader.execute({ seq, line: 6, lines: 1 }, execContext(replay))).toEqual({ seq, text: '3: target', nextOffset: null })
      }
      const child = ctx.sessions.create(undefined, { seed: events, inheritedEventCount: session.seq, meta: { isSeeded: true } })
      expect(await list.execute({}, execContext(child))).toEqual({ results: [], nextBefore: null, readPageChars: 256, searchPageHits: 3 })
      await expect(reader.execute({ seq: legacy.seq }, execContext(child))).rejects.toThrow(RecallError)
      await expect(search.execute({ seq: matches.seq, query: 'target' }, execContext(child))).rejects.toThrow(RecallError)
    } finally {
      await ctx.fiber.dispose()
    }
  })

  it('only folds ended local text results and recovers Unicode pages after replay', async () => {
    const { ctx, ready } = createHarness({ manageContext: true, maxReadChars: 256, defaultSearchLimit: 1 })
    try {
      await ready
      const session = ctx.sessions.create()
      const exec = execContext(session)
      function run(name: string, args: object, caller = exec) {
        const tool = ctx.tools.get(name)
        if (!tool) throw new Error(name)
        return tool.execute(args, caller)
      }
      const list = (args = {}) => run('context_list', args)
      session.append('turn/start', { turn: 1 })
      const position = { turn: 1, step: 1 }
      session.append('step/start', position)
      function add(id: string, text: string, isError = false) {
        const callId = brandString<ToolCallId>(id)
        const call = session.append('tool/call', { ...position, callId, name: 'lookup', arguments: '{}' })
        const message = createToolResultMessage({ callId, content: [{ type: 'text', text }], isError })
        return session.append('tool/result', { ...position, message }, {
          surfaceOp: 'append', sourceEventSeqs: [call.seq],
        })
      }
      const small = add('small', 'OK')
      const failed = add('failure', 'failed', true).seq
      const body = 'a'.repeat(255) + '🦊界'
      const orders = add('orders', 'line\n'.repeat(900) + body + '\nend')
      const { seq } = orders
      const limits = { readPageChars: 256, searchPageHits: 1 }
      expect(await list()).toEqual({ ...limits, results: [], nextBefore: null })
      await expect(run('context_hide', { seq })).rejects.toThrow(RecallError)
      session.append('step/end', position)
      const size = { seq, source: 'tool', tool: 'lookup', lines: 902, readPages: 19, tokens: estimateMessage(orders.data.message) }
      expect(await list()).toEqual({ ...limits, results: [{ ...size, view: 'full', hidden: false, canHide: true }], nextBefore: seq })
      expect(await list({ before: seq })).toEqual({
        ...limits, nextBefore: null,
        results: [{
          seq: small.seq, source: 'tool', tool: 'lookup', view: 'full', lines: 1, readPages: 1,
          tokens: estimateMessage(small.data.message), hidden: false, canHide: false,
        }],
      })
      for (const id of [small.seq, failed, seq + 1, 0]) {
        await expect(run('context_hide', { seq: id })).rejects.toThrow(RecallError)
      }
      await expect(run('context_list', {}, execContext())).rejects.toThrow(RecallError)
      await expect(list({ before: 0 })).rejects.toThrow(RecallError)
      const prior = session.seq
      await run('context_hide', { seq })
      expect(session.seq).toBe(prior + 2)
      expect(await run('context_hide', { seq })).toEqual({ seq, savedMessageTokensEstimate: 0 })
      expect(session.seq).toBe(prior + 2)
      expect(await list()).toEqual({ ...limits, results: [{ ...size, view: 'hidden', hidden: true, canHide: false }], nextBefore: seq })
      for (const args of [{ line: 0 }, { lines: 0 }, { offset: -1 }, { line: 903 }, { offset: 99999 }]) {
        await expect(run('context_read', { seq, ...args })).rejects.toThrow(RecallError)
      }
      const recorded = await ctx.sessionQuery.readSession(session.id)
      const replay = ctx.sessions.create(undefined, { seed: recorded.events })
      const args = { seq, line: 901, lines: 1 }
      const search = (query: string, options = {}) => run('context_search', { query, ...options }, execContext(replay))
      expect(await search('LINE', { contextLines: 1 })).toEqual({
        hits: [{ seq, line: 1, startLine: 1, source: 'tool', tool: 'lookup', hidden: true, excerpt: 'line\nline' }],
        next: { seq, line: 2 },
      })
      expect(await search('line', { cursor: { seq, line: 2 }, contextLines: 1 })).toMatchObject({
        hits: [{ line: 2, startLine: 1, excerpt: 'line\nline\nline' }], next: { seq, line: 3 },
      })
      expect(await search('🦊界', { seq })).toMatchObject({
        hits: [{ line: 901, startLine: 901, excerpt: '...' + 'a'.repeat(157) + '🦊界' }], next: null,
      })
      expect(await search('.*')).toEqual({ hits: [], next: null })
      expect(await search('OK')).toMatchObject({ hits: [{ seq: small.seq, hidden: false }] })
      for (const query of ['   ', 'line\nend', 'q'.repeat(161)]) await expect(search(query)).rejects.toThrow(RecallError)
      for (const options of [{ seq: failed }, { contextLines: -1 }, { cursor: { seq, line: 0 } },
        { cursor: { seq, line: 903 } }, { cursor: { seq: failed, line: 1 } }]) {
        await expect(search('line', options)).rejects.toThrow(RecallError)
      }
      expect(await run('context_read', args, execContext(replay))).toEqual({
        seq, text: 'a'.repeat(255) + '🦊', nextOffset: 256,
      })
      expect(await run('context_read', { ...args, offset: 256 })).toEqual({ seq, text: '界', nextOffset: null })
      const child = ctx.sessions.create(undefined, { seed: recorded.events, inheritedEventCount: session.seq, meta: { isSeeded: true } })
      await expect(run('context_read', args, execContext(child))).rejects.toThrow(RecallError)
      expect(await run('context_search', { query: 'line' }, execContext(child))).toEqual({ hits: [], next: null })
    } finally {
      await ctx.fiber.dispose()
    }
  })

  it('pages across local context sources and preserves protected instructions when folding and replaying', async () => {
    const { ctx, ready } = createHarness({ manageContext: true, maxReadChars: 256, defaultSearchLimit: 2 })
    try {
      await ready
      const session = ctx.sessions.create()
      function run(name: string, args: object, owner = session) {
        const tool = ctx.tools.get(name)
        if (!tool) throw new Error(name)
        return tool.execute(args, execContext(owner))
      }
      function append(source: MessageSource, label: string) {
        const text = '🦊'.repeat(256) + '\nneedle ' + label
        const message = createUserMessage({ source, content: [{ type: 'text', text }] })
        const { seq } = session.append('user/message', message, { surfaceOp: 'append' })
        return { seq, source, text, label, tokens: estimateMessage(message) }
      }
      const catalog = append({
        kind: 'skill-catalog', form: 'catalog', entries: [{ name: 'demo', description: 'needle catalog' }],
      }, 'catalog')
      expect(catalog.seq).toBe(0)
      session.append('turn/start', { turn: 1 })
      const invocation = append({ kind: 'skill-invocation', form: 'instructions', name: 'demo' }, 'invocation')
      const position = { turn: 1, step: 1 }
      session.append('step/start', position)
      const callId = brandString<ToolCallId>('mixed')
      const call = session.append('tool/call', { ...position, callId, name: 'lookup', arguments: '{}' })
      const message = createToolResultMessage({ callId, content: [{ type: 'text', text: 'needle tool' }], isError: false })
      const tool = session.append('tool/result', { ...position, message }, { surfaceOp: 'append', sourceEventSeqs: [call.seq] })
      session.append('step/end', position)
      const memory = append({
        kind: 'memory-baseline', form: 'instructions', baseline: true, workspaceKey: brandString<MemoryWorkspaceKey>('workspace'),
        digest: 'a'.repeat(64), entryCount: 1,
      }, 'memory')
      const instructions = append({
        kind: 'agent-instructions', form: 'instructions', baseline: true,
        changes: [{ action: 'set', scope: '.', path: 'AGENTS.md', digest: 'b'.repeat(40) }],
      }, 'instructions')
      const original = [instructions, memory, invocation, catalog]
      const lookup = { seq: tool.seq, source: 'tool', tool: 'lookup' }
      expect(await run('context_list', {})).toMatchObject({
        results: [{ seq: instructions.seq }, { seq: memory.seq }], nextBefore: memory.seq,
      })
      expect(await run('context_list', { before: memory.seq })).toMatchObject({
        results: [lookup, { seq: invocation.seq }], nextBefore: invocation.seq,
      })
      expect(await run('context_list', { before: invocation.seq })).toMatchObject({
        results: [{ seq: 0 }], nextBefore: null,
      })
      expect(await run('context_list', { source: 'tool' })).toMatchObject({ results: [lookup], nextBefore: null })
      expect(await run('context_search', { query: 'needle', source: 'tool' })).toMatchObject({ hits: [lookup], next: null })
      for (const { source: { kind }, seq, text, label, tokens } of original) {
        const canHide = kind === 'memory-baseline' || kind === 'skill-catalog'
        const identity = { seq, tool: kind, source: kind, hidden: false }
        expect(await run('context_list', { source: kind })).toEqual({
          results: [{ ...identity, canHide, view: 'full', lines: 2, readPages: 2, tokens }],
          nextBefore: null, readPageChars: 256, searchPageHits: 2,
        })
        expect(await run('context_search', { source: kind, query: 'needle' })).toEqual({
          hits: [{ ...identity, line: 2, startLine: 2, excerpt: 'needle ' + label }], next: null,
        })
        expect(await run('context_read', { seq })).toEqual({ seq, text: '🦊'.repeat(256), nextOffset: 256 })
        expect(await run('context_read', { seq, offset: 256 })).toEqual({ seq, text: text.slice(512), nextOffset: null })
      }
      expect(await run('context_search', { query: 'needle' })).toMatchObject({
        hits: [{ seq: instructions.seq }, { seq: memory.seq }], next: { seq: tool.seq, line: 1 },
      })
      expect(await run('context_search', { query: 'needle', cursor: { seq: tool.seq, line: 1 } })).toMatchObject({
        hits: [lookup, { seq: invocation.seq }], next: { seq: 0, line: 2 },
      })
      expect(await run('context_search', { query: 'needle', cursor: { seq: 0, line: 2 } })).toMatchObject({
        hits: [{ seq: 0 }], next: null,
      })
      await expect(run('context_search', { query: 'needle', seq: 0, source: 'tool' })).rejects.toThrow(RecallError)
      await expect(run('context_search', {
        query: 'needle', source: 'skill-catalog', cursor: { seq: memory.seq, line: 2 },
      })).rejects.toThrow(RecallError)
      const prior = session.seq
      for (const { seq } of [invocation, instructions]) {
        await expect(run('context_hide', { seq })).rejects.toThrow(RecallError)
        await expect(run('context_manage', { action: 'restore', seqs: [seq] })).rejects.toThrow(RecallError)
      }
      expect(session.seq).toBe(prior)
      for (const { seq, source, text } of [catalog, memory]) {
        await run('context_hide', { seq })
        const replacement = session.snapshotEvents().at(-1)
        expect(replacement).toMatchObject({ type: 'user/message', sourceEventSeqs: [seq], data: { source } })
        if (replacement?.type !== 'user/message') throw new Error('Missing folded input')
        expect(replacement.data.source).toEqual(source)
        expect(replacement.data.content).toEqual([{
          type: 'text', text: `[Context #${seq} hidden. Use context_read with seq ${seq} to recover the original ${source.kind}.]`,
        }])
        expect(session.snapshotEvents()[seq]).toMatchObject({ data: { source, content: [{ type: 'text', text }] } })
      }
      const { events } = await ctx.sessionQuery.readSession(session.id)
      const replay = ctx.sessions.create(undefined, { seed: events })
      for (const { seq, source, text, label, tokens } of [catalog, memory]) {
        const identity = { seq, source: source.kind, tool: source.kind, hidden: true }
        expect(await run('context_list', { source: source.kind }, replay)).toMatchObject({
          results: [{ ...identity, view: 'hidden', canHide: false, tokens, lines: 2, readPages: 2 }], nextBefore: null,
        })
        expect(await run('context_search', { query: 'needle', seq }, replay)).toMatchObject({
          hits: [{ ...identity, excerpt: 'needle ' + label }], next: null,
        })
        expect(await run('context_read', { seq, line: 2 }, replay)).toEqual({ seq, text: text.split('\n')[1], nextOffset: null })
        expect(await run('context_hide', { seq }, replay)).toEqual({ seq, savedMessageTokensEstimate: 0 })
      }
      const child = ctx.sessions.create(undefined, { seed: events, inheritedEventCount: session.seq, meta: { isSeeded: true } })
      for (const other of [child, ctx.sessions.create()]) {
        expect(await run('context_list', {}, other)).toMatchObject({ results: [], nextBefore: null })
        expect(await run('context_search', { query: 'needle' }, other)).toEqual({ hits: [], next: null })
        await expect(run('context_read', { seq: 0 }, other)).rejects.toThrow(RecallError)
        await expect(run('context_hide', { seq: memory.seq }, other)).rejects.toThrow(RecallError)
      }
    } finally {
      await ctx.fiber.dispose()
    }
  })

  it('recovers a two-entry keep at each replacement and flush cut using only settled protection', async () => {
    const { ctx, ready } = createHarness({ manageContext: true })
    try {
      await ready
      const session = ctx.sessions.create()
      const position = { turn: 1, step: 1 }
      session.append('turn/start', { turn: 1 })
      session.append('step/start', position)
      const sources: MessageSource[] = [
        { kind: 'skill-catalog', form: 'catalog', entries: [{ name: 'demo', description: 'lookup' }] },
        { kind: 'memory-baseline', form: 'instructions', baseline: true, workspaceKey: brandString<MemoryWorkspaceKey>('project'),
          digest: 'a'.repeat(64), entryCount: 1 },
      ]
      const originals = sources.map(source => session.append('user/message', createUserMessage({
        source, content: [{ type: 'text', text: source.kind.repeat(80) }],
      }), { surfaceOp: 'append' }))
      const seqs = originals.map(event => event.seq)
      session.append('step/end', position)
      const log = { turn: 1, step: 2 }
      session.append('step/start', log)
      const manage = ctx.tools.get('context_manage')!
      await manage.execute({ action: 'budget', maxTokens: 0 }, execContext(session))
      const call = {
        type: 'tool-call' as const, id: brandString<ToolCallId>('keep-both'), name: 'context_manage',
        arguments: JSON.stringify({ action: 'keep', seqs, turns: 3 }),
      }
      session.append('assistant/message', {
        ...log, stream: [], message: createAssistantMessage({ content: [call], source: { provider: 'mock', model: 'm' } }),
      }, { surfaceOp: 'append' })
      const callSeq = session.seq
      const batch = await ctx.tools.execute({
        calls: [call], agent: { ctx, session } as Agent, signal: new AbortController().signal, log,
      })
      expect(batch.results[0]?.result.value).toMatchObject({ changed: seqs })
      const events = (await ctx.sessionQuery.readSession(session.id)).events
      let flushed: readonly SessionEvent[] = []
      ctx.on('session/flush', async (owner) => {
        flushed = (await ctx.sessionQuery.readSession(owner.id)).events
      })
      await ctx.sessions.flush(session)
      expect(flushed).toEqual(events)
      for (const [prefix, restored, confirmed] of [
        [events.slice(0, callSeq + 1), 0, false],
        [events.slice(0, callSeq + 3), 1, false],
        [events.slice(0, -1), 2, false],
        [events, 2, true],
        [flushed, 2, true],
      ] as const) {
        const replay = ctx.sessions.create(undefined, { seed: [...prefix, ...interruptedTurnClosers(prefix)] })
        replay.append('turn/start', { turn: 2 })
        const exec = execContext(replay)
        expect(await manage.execute({ action: 'inspect' }, exec)).toMatchObject({
          kept: confirmed ? seqs.map(seq => ({ seq, turns: 2 })) : [],
          unconfirmedCalls: confirmed ? [] : [callSeq],
        })
        for (const [index, event] of originals.entries()) {
          expect(await ctx.tools.get('context_read')!.execute({ seq: event.seq }, exec)).toMatchObject({
            text: event.data.source.kind.repeat(80),
          })
          expect(await ctx.tools.get('context_list')!.execute({ source: event.data.source.kind }, exec)).toMatchObject({
            results: [{ seq: event.seq, hidden: index >= restored, canHide: !confirmed && index < restored }],
          })
        }
        expect(await manage.execute({ action: 'budget', maxTokens: 0 }, exec)).toMatchObject({
          changed: confirmed ? [] : seqs.slice(0, restored),
        })
      }
    } finally {
      await ctx.fiber.dispose()
    }
  })

  it('folds a newly published catalog after first exposure and stops on cancellation or expiry', async () => {
    const { ctx, ready } = createHarness({ manageContext: true })
    try {
      await ready
      const session = ctx.sessions.create()
      const agent = { ctx, session } as Agent
      const signal = new AbortController().signal
      const toolStep = ToolStep.capture(ctx.tools, agent)
      const position = { turn: 1, step: 1 }
      session.append('turn/start', { turn: 1 })
      session.append('step/start', position)
      const configure = async (args: object) => {
        const batch = await ctx.tools.execute({
          calls: [{ type: 'tool-call', name: 'context_manage', id: brandString<ToolCallId>(`fold-${session.seq}`), arguments: JSON.stringify(args) }],
          agent, signal, log: position,
        })
        return batch.results[0]?.result
      }
      expect((await configure({ action: 'autoFold', source: 'agent-instructions', turns: 2 }))?.isError).toBe(true)
      const policy = { action: 'autoFold', source: 'skill-catalog', turns: 1 }
      expect((await configure(policy))?.value).toMatchObject({ policies: [{ source: 'skill-catalog', turns: 1 }] })
      const prepare = async (owner: Session) => {
        const resumed = { ctx, session: owner } as Agent
        await agentEvents(ctx, resumed).waterfall('agent/pre-step', {
          messages: [], ...position, signal, modelSelection: { provider: 'mock', model: 'm' }, toolStep: ToolStep.capture(ctx.tools, resumed),
        }, () => Promise.resolve({ kind: 'enter' as const, messages: [] }))
      }
      const publish = async (shouldFold: boolean) => {
        session.append('step/end', position)
        position.step++
        session.append('step/start', { ...position })
        const event = session.append('user/message', createUserMessage({
          source: { kind: 'skill-catalog', form: 'catalog', entries: [] },
          content: [{ type: 'text', text: 'catalog '.repeat(120) }],
        }), { surfaceOp: 'append' })
        const beforeResponse = (await ctx.sessionQuery.readSession(session.id)).events
        const interrupted = ctx.sessions.create(undefined, { seed: [...beforeResponse, ...interruptedTurnClosers(beforeResponse)] })
        await prepare(interrupted)
        expect(interrupted.surface.nodes).toContain(event.seq)
        session.append('assistant/message', {
          ...position, stream: [], message: createAssistantMessage({
            content: [{ type: 'text', text: 'seen' }], source: { provider: 'mock', model: 'm' },
          }),
        }, { surfaceOp: 'append' })
        session.append('step/end', { ...position })
        expect(session.surface.nodes).toContain(event.seq)
        position.step++
        const seed = (await ctx.sessionQuery.readSession(session.id)).events
        const attempts = shouldFold ? 100 : 1
        for (let restart = 0; restart < attempts; restart++) {
          const replay = ctx.sessions.create(undefined, { seed })
          await prepare(replay)
          expect(replay.surface.nodes.includes(event.seq)).toBe(!shouldFold)
        }
        if (shouldFold) {
          const protectedSession = ctx.sessions.create(undefined, { seed: seed.slice(0, -1) })
          const keep = await ctx.tools.execute({
            calls: [{ type: 'tool-call', id: brandString<ToolCallId>('keep-catalog'), name: 'context_manage',
              arguments: JSON.stringify({ action: 'keep', seqs: [event.seq], turns: 1 }) }],
            agent: { ctx, session: protectedSession } as Agent, signal, log: { turn: 1, step: position.step - 1 },
          })
          expect(keep.results[0]?.result.value).toMatchObject({ kept: [{ seq: event.seq, turns: 1 }] })
          protectedSession.append('step/end', { turn: 1, step: position.step - 1 })
          await prepare(protectedSession)
          expect(protectedSession.surface.nodes).toContain(event.seq)
        }
        await agentEvents(ctx, agent).waterfall('agent/pre-step', {
          messages: [], ...position, signal, modelSelection: { provider: 'mock', model: 'm' }, toolStep,
        }, () => Promise.resolve({ kind: 'enter' as const, messages: [] }))
        session.append('step/start', { ...position })
        return event.seq
      }
      const seq = await publish(true)
      expect(session.surface.nodes).not.toContain(seq)
      expect(await ctx.tools.get('context_read')!.execute({ seq }, execContext(session))).toMatchObject({ text: 'catalog '.repeat(120) })
      expect((await configure({ action: 'stopFold', source: 'skill-catalog' }))?.value).toMatchObject({ policies: [] })
      const next = await publish(false)
      expect(session.surface.nodes).toContain(next)
      await configure(policy)
      session.append('step/end', position)
      session.append('turn/end', { turn: 1, reason: { kind: 'completed' } })
      session.append('turn/start', { turn: 2 })
      expect(await ctx.tools.get('context_manage')!.execute({ action: 'inspect' }, execContext(session))).toMatchObject({ policies: [] })
    } finally {
      await ctx.fiber.dispose()
    }
  })

  it('replays retention and saved selections, budgets only eligible text and restores original positions', async () => {
    const { ctx, ready } = createHarness({ manageContext: true })
    try {
      await ready
      const session = ctx.sessions.create()
      session.append('turn/start', { turn: 1 })
      const position = { turn: 1, step: 1 }
      session.append('step/start', position)
      const catalog = createUserMessage({
        source: { kind: 'skill-catalog', form: 'catalog', entries: [] },
        content: [{ type: 'text', text: 'catalog '.repeat(120) }],
      })
      const first = session.append('user/message', catalog, { surfaceOp: 'append' })
      const callId = brandString<ToolCallId>('lookup')
      const call = session.append('tool/call', { ...position, callId, name: 'lookup', arguments: '{}' })
      const message = createToolResultMessage({ callId, content: [{ type: 'text', text: 'large '.repeat(200) }], isError: false })
      const second = session.append('tool/result', { ...position, message }, { surfaceOp: 'append', sourceEventSeqs: [call.seq] })
      session.append('step/end', position)
      session.append('step/start', { turn: 1, step: 2 })
      const seqs = [first.seq, second.seq]
      async function manage(owner: Session, args: object) {
        const batch = await ctx.tools.execute({
          calls: [{ type: 'tool-call', name: 'context_manage', id: brandString<ToolCallId>(`manage-${owner.seq}`), arguments: JSON.stringify(args) }],
          agent: { ctx, session: owner } as Agent, signal: new AbortController().signal, log: { turn: 1, step: 2 },
        })
        const result = batch.results[0]?.result
        if (!result || result.isError) throw new Error(JSON.stringify(result?.content))
        return result.value
      }
      await manage(session, { action: 'save', name: 'debug', seqs })
      await manage(session, { action: 'keep', seqs: [second.seq], turns: 1 })
      await expect(ctx.tools.get('context_hide')!.execute({ seq: second.seq }, execContext(session))).rejects.toThrow(RecallError)
      const budget = await manage(session, { action: 'budget', maxTokens: 0 })
      expect(budget).toMatchObject({
        changed: [first.seq], protectedSeqs: [second.seq],
        overBudget: estimateMessage(message) + estimateMessage(session.deriveMessages()[0]!),
      })
      const { events } = await ctx.sessionQuery.readSession(session.id)
      const replay = ctx.sessions.create(undefined, { seed: events })
      const state = () => ctx.tools.get('context_manage')!.execute({ action: 'inspect' }, execContext(replay))
      expect(await state()).toMatchObject({ kept: [{ seq: second.seq, turns: 1 }], selections: [{ name: 'debug', seqs }] })
      const child = ctx.sessions.create(undefined, { seed: events, inheritedEventCount: session.seq, meta: { isSeeded: true } })
      expect(await ctx.tools.get('context_manage')!.execute({ action: 'inspect' }, execContext(child))).toMatchObject({
        kept: [], selections: [], tokens: 0,
      })
      const stale = ctx.sessions.create(undefined, { seed: events })
      const newer = createUserMessage({
        source: { kind: 'skill-catalog', form: 'catalog', entries: [{ name: 'updated', description: 'updated' }] },
        content: [{ type: 'text', text: 'new catalog '.repeat(120) }],
      })
      stale.append('user/message', newer, { surfaceOp: 'append' })
      const staleSeq = stale.seq
      await expect(ctx.tools.get('context_manage')!.execute({
        action: 'apply', name: 'debug',
      }, execContext(stale))).rejects.toThrow(RecallError)
      expect(stale.seq).toBe(staleSeq)
      expect(await manage(replay, { action: 'apply', name: 'debug' })).toMatchObject({ changed: [first.seq] })
      expect(replay.deriveMessages().slice(0, 2)).toMatchObject([{ content: catalog.content }, message])
      await manage(replay, { action: 'release', seqs: [second.seq] })
      expect(await state()).toMatchObject({ kept: [] })
      await manage(replay, { action: 'keep', seqs: [second.seq], turns: 1 })
      await manage(replay, { action: 'delete', name: 'debug' })
      expect(await state()).toMatchObject({ selections: [] })
      replay.append('step/end', { turn: 1, step: 2 })
      replay.append('turn/end', { turn: 1, reason: { kind: 'completed' } })
      replay.append('turn/start', { turn: 2 })
      expect(await state()).toMatchObject({ kept: [] })
      const run = (args: object) => ctx.tools.get('context_manage')!.execute(args, execContext(replay))
      expect(await run({ action: 'budget', maxTokens: 0 })).toMatchObject({ changed: seqs })
      const prior = replay.seq
      for (const args of [
        { action: 'restore', seqs: [] }, { action: 'restore', seqs: [first.seq, first.seq] },
        { action: 'budget', maxTokens: -1 }, { action: 'budget', maxTokens: 1, seqs },
        { action: 'keep', turns: 0, seqs }, { action: 'apply', name: 'debug' }, { action: 'inspect', name: 'debug' },
      ]) await expect(run(args)).rejects.toThrow(RecallError)
      await expect(run({ action: 'restore', seqs: [first.seq, prior] })).rejects.toThrow(RecallError)
      expect(replay.seq).toBe(prior)
      expect(await run({ action: 'restore', seqs })).toMatchObject({ changed: seqs })
      expect(replay.deriveMessages().slice(0, 2)).toMatchObject([{ content: catalog.content }, message])
      expect(await ctx.tools.get('context_list')!.execute({}, execContext(replay))).toMatchObject({
        results: [{ seq: second.seq, canHide: true }, { seq: first.seq, canHide: true }], nextBefore: null,
      })
      const hide = () => ctx.tools.get('context_hide')!.execute({ seq: second.seq }, execContext(replay))
      const start = replay.seq
      await Promise.allSettled([hide(), hide()])
      expect(replay.seq).toBe(start + 2)
      expect(await run({ action: 'restore', seqs })).toMatchObject({ changed: [second.seq] })
      await hide()
      const folded = replay.eventAt(replay.surface.nodes[1]!)
      if (folded?.type !== 'tool/result') throw new Error('Expected a folded tool message')
      const target = folded.seq
      replay.append([
        ['compaction/prune', {
          shadowedRange: { start: target, end: target }, shadowedSeqs: [target],
          shadowedTokenCount: estimateMessage(folded.data.message),
        }],
        ['tool/result', { ...second.data, message: { ...message, content: [{ type: 'text', text: 'unrelated replacement' }] } }, {
          surfaceOp: { op: 'replace', startSeq: target, endSeq: target }, sourceEventSeqs: [target],
        }],
      ])
      const staleLength = replay.seq
      await expect(run({ action: 'restore', seqs })).rejects.toThrow(RecallError)
      expect(replay.seq).toBe(staleLength)
    } finally {
      await ctx.fiber.dispose()
    }
  })

  it.each(['a', 'b'])('keeps superseded catalogs and memory snapshots read-only after publishing version %s over a', async (next) => {
    const { ctx, ready } = createHarness({ manageContext: true })
    try {
      await ready
      const session = ctx.sessions.create()
      const exec = execContext(session)
      const record = (source: MessageSource) => session.append('user/message', createUserMessage({
        source, content: [{ type: 'text', text: 'snapshot '.repeat(80) }],
      }), { surfaceOp: 'append' }).seq
      const versions = ['a', next].map(version => ({
        catalog: record({ kind: 'skill-catalog', form: 'catalog', entries: [{ name: version, description: version }] }),
        memory: record({
          kind: 'memory-baseline', form: 'instructions', baseline: true, workspaceKey: brandString<MemoryWorkspaceKey>('workspace'),
          digest: version.repeat(64), entryCount: 1,
        }),
      }))
      const [old, latest] = versions
      if (!old || !latest) throw new Error('Missing versions')
      expect(await ctx.tools.get('context_list')!.execute({}, exec)).toMatchObject({
        results: [
          { seq: latest.memory, canHide: true }, { seq: latest.catalog, canHide: true },
          { seq: old.memory, canHide: false }, { seq: old.catalog, canHide: false },
        ],
      })
      const before = session.seq
      for (const seq of Object.values(old)) {
        await expect(ctx.tools.get('context_hide')!.execute({ seq }, exec)).rejects.toThrow(RecallError)
        expect(await ctx.tools.get('context_read')!.execute({ seq }, exec)).toMatchObject({ seq, text: 'snapshot '.repeat(80) })
      }
      expect(session.seq).toBe(before)
    } finally {
      await ctx.fiber.dispose()
    }
  })

  it('reads combined workspace baseline and scoped updates in block order and keeps both protected', async () => {
    const { ctx, ready } = createHarness({ manageContext: true })
    try {
      await ready
      const session = ctx.sessions.create()
      const exec = execContext(session)
      const baseline = 'workspace rules\n'.repeat(20)
      const update = 'nested rules\n'.repeat(20)
      const { seq } = session.append('user/message', createUserMessage({
        source: { kind: 'agent-instructions', form: 'instructions', baseline: true, changes: [
          { action: 'set', scope: '.', path: 'AGENTS.md', digest: 'a'.repeat(40) },
          { action: 'set', scope: 'src', path: 'src/AGENTS.md', digest: 'b'.repeat(40) },
        ] },
        content: [{ type: 'text', text: baseline }, { type: 'text', text: update }],
      }), { surfaceOp: 'append' })
      expect(await ctx.tools.get('context_read')!.execute({ seq }, exec)).toMatchObject({ text: baseline + update })
      expect(await ctx.tools.get('context_manage')!.execute({ action: 'budget', maxTokens: 0 }, exec)).toMatchObject({
        changed: [], protectedSeqs: [seq],
      })
      await expect(ctx.tools.get('context_hide')!.execute({ seq }, exec)).rejects.toThrow(RecallError)
    } finally {
      await ctx.fiber.dispose()
    }
  })

  it('excludes ordinary user imitations, multiple catalog blocks and a replacement with altered catalog metadata', async () => {
    const { ctx, ready } = createHarness({ manageContext: true })
    try {
      await ready
      const session = ctx.sessions.create()
      const source = { kind: 'skill-catalog', form: 'catalog', entries: [{ name: 'demo', description: 'example' }] } as const
      const content = [{ type: 'text', text: '<available_skills>needle</available_skills>'.repeat(20) }] as const
      const original = createUserMessage({ source, content })
      const { seq } = session.append('user/message', original, { surfaceOp: 'append' })
      const user = createUserMessage({ source: { kind: 'user' }, content })
      const split = createUserMessage({ source, content: [...content, ...content] })
      const plain = session.append('user/message', user, { surfaceOp: 'append' })
      const approval = session.append('user/message', createUserMessage({
        source: { kind: 'user-approval' }, content,
      }), { surfaceOp: 'append' })
      const system = session.append('system/message', {
        turn: 1, step: 1, message: createSystemMessage(content[0].text),
      }, { surfaceOp: 'append' })
      const multi = session.append('user/message', split, { surfaceOp: 'append' })
      const forged = createUserMessage({
        source: { ...source, update: true },
        content: [{ type: 'text', text: `[Context #${seq} hidden. Use context_read with seq ${seq} to recover the original skill-catalog.]` }],
      })
      session.append([
        ['compaction/prune', { shadowedRange: { start: seq, end: seq }, shadowedSeqs: [seq], shadowedTokenCount: estimateMessage(original) }],
        ['user/message', forged, { surfaceOp: { op: 'replace', startSeq: seq, endSeq: seq }, sourceEventSeqs: [seq] }],
      ])
      const exec = execContext(session)
      expect(await ctx.tools.get('context_list')!.execute({}, exec)).toMatchObject({ results: [], nextBefore: null })
      expect(await ctx.tools.get('context_search')!.execute({ query: 'needle' }, exec)).toEqual({ hits: [], next: null })
      for (const id of [seq, plain.seq, approval.seq, system.seq, multi.seq]) {
        await expect(ctx.tools.get('context_read')!.execute({ seq: id }, exec)).rejects.toThrow(RecallError)
        await expect(ctx.tools.get('context_hide')!.execute({ seq: id }, exec)).rejects.toThrow(RecallError)
      }
    } finally {
      await ctx.fiber.dispose()
    }
  })

  it('validates config defaults and rejects unknown keys or invalid bounds', () => {
    expect(resolveToolRecallConfig()).toEqual({
      maxReadChars: 8_000,
      defaultSearchLimit: 10,
      maxSearchLimit: 50,
      snippetContextChars: 160,
    })
    expect(resolveToolRecallConfig({
      maxReadChars: 512,
      defaultSearchLimit: 5,
      maxSearchLimit: 20,
      snippetContextChars: 40,
    })).toEqual({
      maxReadChars: 512,
      defaultSearchLimit: 5,
      maxSearchLimit: 20,
      snippetContextChars: 40,
    })
    expect(() => resolveToolRecallConfig({ extra: 1 } as toolRecall.ToolRecallConfig)).toThrow(RecallError)
    expect(() => resolveToolRecallConfig({ maxReadChars: 100 })).toThrow(RecallError)
    expect(() => resolveToolRecallConfig({ referenceThreshold: -1 })).toThrow(RecallError)
    expect(() => resolveToolRecallConfig({ previewReadThreshold: 100 })).toThrow(RecallError)
    expect(() => resolveToolRecallConfig({ manageContext: true, previewReadThreshold: -1 })).toThrow(RecallError)
    expect(() => resolveToolRecallConfig({ defaultSearchLimit: 0 })).toThrow(RecallError)
    expect(() => resolveToolRecallConfig({ maxSearchLimit: 0 })).toThrow(RecallError)
    expect(() => resolveToolRecallConfig({ snippetContextChars: 10 })).toThrow(RecallError)
    expect(() => resolveToolRecallConfig({ defaultSearchLimit: 20, maxSearchLimit: 10 })).toThrow(RecallError)
  })

  it('parses valid checkpoint ids and rejects malformed or negative ids', () => {
    expect(parseCheckpointSeq('c12')).toBe(SessionSeq(12))
    expect(parseCheckpointSeq(' 7 ')).toBe(SessionSeq(7))
    expect(parseCheckpointSeq(4)).toBe(SessionSeq(4))
    expect(() => parseCheckpointSeq(-1)).toThrow(RecallError)
    expect(() => parseCheckpointSeq(-0)).toThrow(RecallError)
    expect(() => parseCheckpointSeq(1.5)).toThrow(RecallError)
    expect(() => parseCheckpointSeq('c')).toThrow(RecallError)
    expect(() => parseCheckpointSeq('c-2')).toThrow(RecallError)
    expect(() => parseCheckpointSeq('c99999999999999999999999')).toThrow(RecallError)
  })
})

describe('tool-recall plugin', () => {
  it('registers prompt section and tools, supports two-hop read/search, and disposes cleanly', async () => {
    const { ctx, ready, recallFiber } = createHarness({
      maxReadChars: 256,
      defaultSearchLimit: 2,
      maxSearchLimit: 10,
      snippetContextChars: 30,
    })
    await ready

    const readTool = ctx.tools.get('history_read')
    const searchTool = ctx.tools.get('history_search')
    expect(readTool).toBeDefined()
    expect(searchTool).toBeDefined()
    expect(readTool?.isConcurrencySafe?.({ checkpoint: 'c1' })).toBe(true)
    expect(searchTool?.isConcurrencySafe?.({ query: 'foo' })).toBe(true)
    expect(readTool?.presentCall?.({ checkpoint: 'c1' })).toEqual({
      card: 'generic',
      title: 'Read checkpoint history',
      kind: 'read',
      rawInput: { checkpoint: 'c1' },
    })
    expect(searchTool?.presentCall?.({ query: 'foo' })).toEqual({
      card: 'generic',
      title: 'Search checkpoint history',
      kind: 'read',
      rawInput: { query: 'foo' },
    })

    const promptSnapshot = await ctx.systemPrompt.assemble({})
    expect(promptSnapshot.sections.some(s => s.name === 'tool:recall')).toBe(true)

    const { session, stateSummarySeq, stubSummarySeq, orphanStartSeq, userSeq } = seedTwoHopSession(ctx)

    // Stub read shows [prior state checkpoint] and footer verbatim (two-hop chain).
    const stubRead = await readTool!.execute(
      { checkpoint: `c${stubSummarySeq}` },
      execContext(session),
    ) as toolRecall.HistoryReadValue
    expect(stubRead.checkpoint).toBe(`c${stubSummarySeq}`)
    expect(stubRead.transcript).toContain('[prior state checkpoint]')
    expect(stubRead.transcript).toContain(`[state checkpoint c${stateSummarySeq}:`)
    expect(stubRead.truncated).toBe(false)
    expect(stubRead.nextOffset).toBeNull()
    expect(readTool!.output.render({}, JSON.parse(JSON.stringify(stubRead)) as unknown as Parameters<NonNullable<typeof readTool>['output']['render']>[1])).toEqual([
      { type: 'text', text: JSON.stringify(stubRead) },
    ])

    // Pagination + surrogate-pair safety on state checkpoint transcript.
    const fullState = await readTool!.execute(
      { checkpoint: stateSummarySeq },
      execContext(session),
    ) as toolRecall.HistoryReadValue
    const emojiIdx = fullState.transcript.indexOf('\u{1F600}')
    expect(emojiIdx).toBeGreaterThan(0)

    const page1 = await readTool!.execute(
      { checkpoint: `c${stateSummarySeq}`, offset: 0, limitChars: emojiIdx + 1 },
      execContext(session),
    ) as toolRecall.HistoryReadValue
    expect(page1.truncated).toBe(true)
    expect(page1.nextOffset).toBe(emojiIdx)
    expect(page1.transcript.endsWith('\uD83D')).toBe(false)

    // Mid-pair offset steps forward cleanly; single-char limit on surrogate pair advances past pair.
    const singlePair = await readTool!.execute(
      { checkpoint: `c${stateSummarySeq}`, offset: emojiIdx, limitChars: 1 },
      execContext(session),
    ) as toolRecall.HistoryReadValue
    expect(singlePair.transcript).toBe('\u{1F600}')

    const midPair = await readTool!.execute(
      { checkpoint: `c${stateSummarySeq}`, offset: emojiIdx + 1, limitChars: 5 },
      execContext(session),
    ) as toolRecall.HistoryReadValue
    expect(midPair.transcript.startsWith('\uDE00')).toBe(false)

    // Two-hop search finds text ONLY inside the superseded state checkpoint's shadowed span!
    const twoHop = await searchTool!.execute(
      { query: 'rare_token_in_state' },
      execContext(session),
    ) as toolRecall.HistorySearchValue
    expect(twoHop.matched).toBe(1)
    expect(twoHop.truncated).toBe(false)
    expect(twoHop.hits).toHaveLength(1)
    expect(twoHop.hits[0]).toMatchObject({
      checkpoint: `c${stateSummarySeq}`,
      seq: userSeq,
      role: 'user',
    })
    expect(twoHop.hits[0]?.snippet).toContain('RARE_TOKEN_IN_STATE')
    expect(searchTool!.output.render({}, JSON.parse(JSON.stringify(twoHop)) as unknown as Parameters<NonNullable<typeof searchTool>['output']['render']>[1])).toEqual([
      { type: 'text', text: JSON.stringify(twoHop) },
    ])

    // Search skips system/message and reasoning blocks.
    const missSys = await searchTool!.execute(
      { query: 'NEEDLE_SYS' },
      execContext(session),
    ) as toolRecall.HistorySearchValue
    expect(missSys.matched).toBe(0)
    expect(missSys.hint).toContain(`c${stateSummarySeq}`)
    expect(missSys.hint).toContain(`c${stubSummarySeq}`)

    const missReasoning = await searchTool!.execute(
      { query: 'NEEDLE_REASONING' },
      execContext(session),
    ) as toolRecall.HistorySearchValue
    expect(missReasoning.matched).toBe(0)

    // Search tool-call and tool/result + truncation when limit=1.
    const toolHit = await searchTool!.execute(
      { query: 'alpha.ts', checkpoint: `c${stateSummarySeq}` },
      execContext(session),
    ) as toolRecall.HistorySearchValue
    expect(toolHit.hits[0]?.role).toBe('assistant')

    const toolResultHit = await searchTool!.execute(
      { query: 'SECOND_MATCH' },
      execContext(session),
    ) as toolRecall.HistorySearchValue
    expect(toolResultHit.hits[0]?.role).toBe('tool')

    // Snippet surrogate boundary safety on emojis immediately flanking a match.
    const emojiSnippet = await searchTool!.execute(
      { query: 'SNIPPET_TARGET' },
      execContext(session),
    ) as toolRecall.HistorySearchValue
    expect(emojiSnippet.hits[0]?.snippet).toContain('SNIPPET_TARGET')
    expect(emojiSnippet.hits[0]?.snippet.startsWith('...\uDE00')).toBe(false)
    expect(emojiSnippet.hits[0]?.snippet.endsWith('\uD83D...')).toBe(false)
    const exactEmojiStart = await searchTool!.execute(
      { query: 'y'.repeat(1) },
      execContext(session),
    ) as toolRecall.HistorySearchValue
    expect(exactEmojiStart.matched).toBeGreaterThanOrEqual(1)

    // Match near the very end triggers snippet left-shift; synthetic exact-boundary emojis cover surrogate guards.
    const { executeHistoryRead, executeHistorySearch } = await import('@deepseek-ai/dsh-tool-recall/src/recall.ts')
    const baseCfg = resolveToolRecallConfig({ maxReadChars: 256, defaultSearchLimit: 10, maxSearchLimit: 50, snippetContextChars: 30 })
    const fakeSys = {
      type: 'system/message' as const,
      seq: SessionSeq(0),
      time: 0,
      data: { turn: 1, step: 1, message: createSystemMessage('sys') },
      surfaceOp: 'append' as const,
    }
    const emptyUser = {
      type: 'user/message' as const,
      seq: SessionSeq(1),
      time: 0,
      data: createUserMessage({ content: [{ type: 'text', text: '' }], source: { kind: 'user' } }),
      surfaceOp: 'append' as const,
    }
    const emptyAsst = {
      type: 'assistant/message' as const,
      seq: SessionSeq(2),
      time: 0,
      data: {
        turn: 1,
        step: 1,
        stream: [],
        message: createAssistantMessage({ content: [{ type: 'reasoning', text: 'r' }], source: { provider: 'm', model: 'm' } }),
      },
      surfaceOp: 'append' as const,
    }
    const emptyTool = {
      type: 'tool/result' as const,
      seq: SessionSeq(3),
      time: 0,
      data: {
        turn: 1,
        step: 1,
        message: createToolResultMessage({ callId: brandString<ToolCallId>('tc'), content: [{ type: 'text', text: '' }], isError: false }),
      },
      surfaceOp: 'append' as const,
    }
    // 8 chars padding before 14-char match => start=matchIndex-8; place emoji at [matchIndex-9, matchIndex-8]
    // and [matchIndex+21, matchIndex+22] so start hits low surrogate and end hits between high/low surrogate.
    const emojiEdgeUser = {
      type: 'user/message' as const,
      seq: SessionSeq(4),
      time: 0,
      data: createUserMessage({
        content: [{ type: 'text', text: `${'a'.repeat(10)}\u{1F600}1234567SNIPPET_TARGET1234567\u{1F600}${'b'.repeat(20)}END_ANCHOR` }],
        source: { kind: 'user' },
      }),
      surfaceOp: 'append' as const,
    }
    const fakeSummary = {
      type: 'compaction/summary' as const,
      seq: SessionSeq(5),
      time: 0,
      data: {
        compactionId: brandString<CompactionId>('cmp-synth'),
        summary: [{ type: 'text' as const, text: 's' }],
        shadowedRange: { start: SessionSeq(0), end: SessionSeq(4) },
        shadowedSeqs: [SessionSeq(0), SessionSeq(1), SessionSeq(2), SessionSeq(3), SessionSeq(4), SessionSeq(99)],
        shadowedTokenCount: 1,
        provider: 'm',
        model: 'm',
      },
    }
    const fakeCtx = {
      sessionQuery: {
        readSession: () => Promise.resolve({
          session: session.header,
          inheritedEventCount: 0,
          events: [fakeSys, emptyUser, emptyAsst, emptyTool, emojiEdgeUser, fakeSummary],
        }),
      },
    } as never
    const synthRead = await executeHistoryRead(fakeCtx, baseCfg, { checkpoint: 'c5' }, execContext(session))
    expect(synthRead.checkpoint).toBe('c5')
    const edgeHit = await executeHistorySearch(fakeCtx, baseCfg, { query: 'SNIPPET_TARGET' }, execContext(session))
    expect(edgeHit.hits[0]?.snippet.includes('\u{1F600}')).toBe(false)
    const endHit = await executeHistorySearch(fakeCtx, baseCfg, { query: 'END_ANCHOR' }, execContext(session))
    expect(endHit.hits[0]?.snippet).toContain('END_ANCHOR')
    const shortHit = await executeHistorySearch(
      {
        sessionQuery: {
          readSession: () => Promise.resolve({
            session: session.header,
            inheritedEventCount: 0,
            events: [
              {
                type: 'user/message' as const,
                seq: SessionSeq(0),
                time: 0,
                data: createUserMessage({ content: [{ type: 'text', text: 'short ok' }], source: { kind: 'user' } }),
                surfaceOp: 'append' as const,
              },
              {
                type: 'compaction/summary' as const,
                seq: SessionSeq(1),
                time: 0,
                data: {
                  compactionId: brandString<CompactionId>('cmp-short'),
                  summary: [{ type: 'text' as const, text: 's' }],
                  shadowedRange: { start: SessionSeq(0), end: SessionSeq(0) },
                  shadowedSeqs: [SessionSeq(0)],
                  shadowedTokenCount: 1,
                  provider: 'm',
                  model: 'm',
                },
              },
            ],
          }),
        },
      } as never,
      baseCfg,
      { query: 'short' },
      execContext(session),
    )
    expect(shortHit.hits[0]?.snippet).toBe('short ok')

    const limited = await searchTool!.execute(
      { query: 'turn', limit: 1 },
      execContext(session),
    ) as toolRecall.HistorySearchValue
    expect(limited.hits).toHaveLength(1)
    expect(limited.truncated).toBe(true)

    // Error paths: non-agent caller, orphaned compaction/start, invalid offset/limit/query.
    await expect(readTool!.execute({ checkpoint: `c${stateSummarySeq}` }, execContext())).rejects.toMatchObject({
      code: 'RECALL_AGENT_REQUIRED',
    })
    await expect(searchTool!.execute({ query: 'abc' }, execContext())).rejects.toMatchObject({
      code: 'RECALL_AGENT_REQUIRED',
    })
    await expect(readTool!.execute({ checkpoint: `c${orphanStartSeq}` }, execContext(session))).rejects.toMatchObject({
      code: 'RECALL_CHECKPOINT_NOT_FOUND',
    })
    await expect(readTool!.execute({ checkpoint: 'c999' }, execContext(session))).rejects.toMatchObject({
      code: 'RECALL_CHECKPOINT_NOT_FOUND',
    })
    await expect(readTool!.execute(
      { checkpoint: `c${stateSummarySeq}`, offset: -1 },
      execContext(session),
    )).rejects.toMatchObject({ code: 'RECALL_INVALID_ARGS' })
    await expect(readTool!.execute(
      { checkpoint: `c${stateSummarySeq}`, limitChars: 0 },
      execContext(session),
    )).rejects.toMatchObject({ code: 'RECALL_INVALID_ARGS' })
    await expect(readTool!.execute(
      { checkpoint: `c${stateSummarySeq}`, offset: 99999 },
      execContext(session),
    )).rejects.toMatchObject({ code: 'RECALL_INVALID_ARGS' })
    await expect(searchTool!.execute({ query: '   ' }, execContext(session))).rejects.toMatchObject({
      code: 'RECALL_INVALID_ARGS',
    })
    await expect(searchTool!.execute({ query: 'x', limit: 0 }, execContext(session))).rejects.toMatchObject({
      code: 'RECALL_INVALID_ARGS',
    })

    // Empty-session zero-match hint reports available: none.
    const emptySession = ctx.sessions.create(brandString<SessionId>('recall-empty'))
    const emptySearch = await searchTool!.execute({ query: 'anything' }, execContext(emptySession)) as toolRecall.HistorySearchValue
    expect(emptySearch.hint).toContain('available: none')

    // Overlapping compaction/summary spans deduplicate scanned events and hits.
    const dupSession = ctx.sessions.create(brandString<SessionId>('recall-dup-spans'))
    dupSession.append('turn/start', { turn: 1 })
    const dupMsg = dupSession.append('user/message', createUserMessage({
      content: [{ type: 'text', text: 'Shared span OVERLAP_NEEDLE appears once' }],
      source: { kind: 'user' },
    }), { surfaceOp: 'append' })
    const cmpDupA = brandString<CompactionId>('cmp-dup-a')
    const cmpDupB = brandString<CompactionId>('cmp-dup-b')
    dupSession.append('compaction/summary', {
      compactionId: cmpDupA,
      summary: [{ type: 'text', text: 'First overlap' }],
      shadowedRange: { start: dupMsg.seq, end: dupMsg.seq },
      shadowedSeqs: [dupMsg.seq],
      shadowedTokenCount: 10,
      provider: 'mock',
      model: 'm',
    })
    dupSession.append('compaction/summary', {
      compactionId: cmpDupB,
      summary: [{ type: 'text', text: 'Second overlap' }],
      shadowedRange: { start: dupMsg.seq, end: dupMsg.seq },
      shadowedSeqs: [dupMsg.seq],
      shadowedTokenCount: 10,
      provider: 'mock',
      model: 'm',
    })
    const dupSearch = await searchTool!.execute({ query: 'OVERLAP_NEEDLE' }, execContext(dupSession)) as toolRecall.HistorySearchValue
    expect(dupSearch.scannedCheckpoints).toBe(2)
    expect(dupSearch.scannedEvents).toBe(1)
    expect(dupSearch.matched).toBe(1)

    // Dispose unregisters both tools and prompt section (HMR safety).
    await (await recallFiber).dispose()
    expect(ctx.tools.get('history_read')).toBeUndefined()
    expect(ctx.tools.get('history_search')).toBeUndefined()
  })
})
