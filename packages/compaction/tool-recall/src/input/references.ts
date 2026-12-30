/** Select recoverable read excerpts and publish references for the following request. */
import type { Context } from '@deepseek-ai/cordis'
import type { Session, SessionEvent } from '@deepseek-ai/dsh-session'
import { estimateMessage } from '@deepseek-ai/dsh-token-meter/estimate'
import type { ToolDefinition } from '@deepseek-ai/dsh-tools'
import type { ResolvedToolRecallConfig } from '../config.ts'
import { changeView, eligibleCall, previewText, readSelection, replaceResult, results } from '../context.ts'
import { managementState } from '../retention.ts'
import { foldable } from '../sources.ts'
import { resultSize } from '../cost.ts'
import { selectedText } from '../search.ts'

/**
 * Register next-step previews and automatic folds gated by live recovery tools.
 * @param ctx - Recall plugin scope.
 * @param config - Page limits shared with the context tools.
 * @param threshold - Minimum length for a reference hint.
 * @param previewThreshold - Minimum length for an automatic preview.
 * @param reader - Exact registration that recovers lines.
 * @param search - Exact registration that locates matches.
 */
export function registerReferences(
  ctx: Context, config: ResolvedToolRecallConfig, threshold: number, previewThreshold: number,
  reader: ToolDefinition, search: ToolDefinition,
): void {
  const ready = new WeakMap<Session, { event: SessionEvent<'tool/result'>; name: string }[]>()
  const injected = new WeakMap<Session, Set<number>>()
  ctx.on('session/created', (session) => {
    // Seed events bypass session/event. Check the last step once on resume.
    if (session.seq > session.inheritedEventCount) injected.set(session, new Set())
  })
  const batches = new WeakMap<Session, {
    calls: Map<number, SessionEvent<'tool/call'>>
    entries: { event: SessionEvent<'tool/result'>; name: string }[]
  }>()
  ctx.on('session/event', (session, event) => {
    if (event.type === 'step/start') {
      batches.set(session, { calls: new Map(), entries: [] })
      return
    }
    const batch = batches.get(session)
    if (!batch) return
    if (event.type === 'user/message' && event.surfaceOp === 'append' && foldable(event.data.source.kind)) {
      const pending = injected.get(session) ?? new Set<number>()
      pending.add(event.seq)
      injected.set(session, pending)
    }
    if (event.type === 'tool/call') batch.calls.set(event.seq, event)
    if (event.type === 'tool/result') {
      const block = event.data.message.content[0]
      const source = event.sourceEventSeqs?.[0]
      if (source === undefined || block?.type !== 'text') return
      const name = eligibleCall(event, batch.calls.get(source))
      const preview = name === 'read' && (readSelection(event) || (previewThreshold > 0 && block.text.length >= previewThreshold))
      if (name && (preview || (threshold > 0 && block.text.length >= threshold))) batch.entries.push({ event, name })
    }
    if (event.type === 'step/end') {
      ready.set(session, batch.entries)
      batches.delete(session)
    }
  })
  ctx.on('agent/pre-step', async ({ agent, signal, toolStep }, next) => {
    const session = agent.session
    const entries = ready.get(session)
    const pending = injected.get(session)
    if ((!entries?.length && !pending) || signal.aborted || !toolStep) return next()
    const snapshot = pending && await ctx.sessionQuery.readSession(session.id)
    signal.throwIfAborted()
    if (pending && snapshot && !pending.size) {
      for (let i = snapshot.events.length - 1; i >= session.inheritedEventCount; i--) {
        const event = snapshot.events[i]
        if (event?.type === 'step/start') break
        if (event?.type === 'user/message' && event.surfaceOp === 'append' && foldable(event.data.source.kind)) {
          pending.add(event.seq)
        }
      }
    }
    const { direct, catalog } = toolStep.available(name => ctx.tools.get(name, agent))
    const reachable = (tool: ToolDefinition) => direct.includes(tool) || catalog?.entries.includes(tool)
    if (!reachable(reader) || !reachable(search)) return next()
    if (pending && snapshot && snapshot.events.length === session.seq && ctx.sessions.get(session.id) === session) {
      const { policies, kept } = managementState(session, snapshot.events)
      const response = snapshot.events.findLastIndex(event => event.type === 'assistant/message')
      if (policies.size) {
        const items = [...results(session, snapshot.events, signal, config)].filter((item) => {
          if (item.source !== 'skill-catalog' && item.source !== 'memory-baseline') return false
          const policy = policies.get(item.source)
          const seq = item.event.seq
          return policy && seq > policy.after && pending.has(seq) && seq < response
            && !kept.has(seq) && item.manageable && item.current === item.event
        })
        changeView(session, items, true)
      }
      for (const seq of pending) if (seq < response || !policies.size) pending.delete(seq)
      if (!pending.size) injected.delete(session)
    }
    for (const { name, event } of entries ?? []) {
      if (name !== 'read' || !session.surface.nodes.includes(event.seq)
        || session.deriveEventMessage(event) !== event.data.message) continue
      const block = event.data.message.content[0]
      if (block?.type !== 'text') continue
      const selection = readSelection(event)
      if (selection) {
        const result = selectedText(event.seq, block.text, selection, config)
        if (result) {
          replaceResult(session, event, result)
          continue
        }
      }
      if (!previewThreshold || block.text.length < previewThreshold) continue
      const { readPages } = resultSize(block.text, config.maxReadChars)
      const hint = ` Estimated ${estimateMessage(event.data.message)} tokens. Read ${readPages} pages at ${config.maxReadChars} code points, search up to ${config.defaultSearchLimit} hits/page.`
      const preview = previewText(event.seq, block.text, hint)
      if (preview.length < block.text.length) replaceResult(session, event, preview)
    }
    return next()
  })
  if (!threshold) return
  ctx.systemPrompt.context({
    name: 'tool:result-references',
    order: 230,
    interpolate: false,
    text: ({ agent }) => {
      if (!agent) return ''
      const session = agent.session
      const entries = ready.get(session)
      if (!entries?.length) return ''
      const refs = []
      for (const { event, name } of entries) {
        const block = event.data.message.content[0]
        if (block?.type !== 'text' || block.text.length < threshold) continue
        if (!session.surface.nodes.includes(event.seq) || session.deriveEventMessage(event) !== event.data.message) continue
        refs.push({
          seq: event.seq, tool: name, tokens: estimateMessage(event.data.message),
          ...resultSize(block.text, config.maxReadChars),
        })
      }
      if (!refs.length) return ''
      return `Large results (estimated tokens): ${JSON.stringify(refs)}. Use seq directly. Keep needed results. For later excerpts, use context_hide, then context_search by keyword or context_read by result line (1-based). Load via load_tools if needed. Hide can accompany an independent call.`
    },
  })
}
