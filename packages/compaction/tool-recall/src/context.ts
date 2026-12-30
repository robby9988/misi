/** Session evidence shared by input previews and model-directed context controls. */
import { isDeepStrictEqual } from 'node:util'
import { createUserMessage, extractTextContent } from '@deepseek-ai/dsh-llm/message'
import type { ResolvedToolRecallConfig } from './config.ts'
import { type contextSources, selectedText } from './search.ts'
import { foldable, reference, sourceName } from './sources.ts'
import type { Session, SessionEvent, SessionEventInput } from '@deepseek-ai/dsh-session'
import { estimateMessage } from '@deepseek-ai/dsh-token-meter/estimate'
import { resultSize } from './cost.ts'
import { RecallError } from './errors.ts'

const controls = new Set(['context_list', 'context_hide', 'context_read', 'context_search', 'context_manage'])

function legacyMarker(seq: number): string {
  return `[Result #${seq} hidden. Use context_read with seq ${seq} to retrieve it.]`
}

/**
 * Format the recovery instructions for a hidden tool result.
 * @param seq - Original result in this Session.
 * @returns Durable reference used for manual folds.
 */
export function marker(seq: number): string {
  return `[Result #${seq} hidden. Use context_search for keywords or context_read for lines with seq ${seq}.]`
}

/**
 * Match a successful single-text result to its originating non-control call.
 * @param event - Result under consideration.
 * @param call - Referenced call from the same Session.
 * @returns The tool name when the completed text can be managed.
 */
export function eligibleCall(event: SessionEvent<'tool/result'>, call: SessionEvent | undefined): string | undefined {
  const { message, turn, step } = event.data
  if (event.surfaceOp !== 'append' || message.isError || message.content.length !== 1
    || message.content[0]?.type !== 'text' || event.sourceEventSeqs?.length !== 1
    || call?.type !== 'tool/call' || call.seq !== event.sourceEventSeqs[0] || controls.has(call.data.name)
    || call.data.callId !== message.source.callId || call.data.turn !== turn || call.data.step !== step) return
  return call.data.name
}

/**
 * Recover file search parameters from persisted result metadata.
 * @param event - Result carrying the original read selection.
 * @returns File query and bounds when recorded by the file tool.
 */
export function readSelection(event: SessionEvent<'tool/result'>): Parameters<typeof selectedText>[2] | undefined {
  const meta = event.data.meta
  if (!meta || typeof meta !== 'object' || Array.isArray(meta) || typeof meta.readQuery !== 'string'
    || typeof meta.contextLines !== 'number' || typeof meta.offset !== 'number' || typeof meta.totalLines !== 'number') return
  return { query: meta.readQuery, contextLines: meta.contextLines, offset: meta.offset, totalLines: meta.totalLines }
}

/**
 * Retain the beginning and end of a read window without splitting Unicode code points.
 * @param seq - Original result number.
 * @param text - Recorded read window.
 * @param hint - Cost information with its leading space. Omit for legacy previews.
 * @returns Stable preview also recognized when recovering a folded result.
 */
export function previewText(seq: number, text: string, hint = ''): string {
  const chars = Array.from(text)
  const lines = text.split('\n').length
  return `[Read preview #${seq}: ${lines} result lines.${hint}`
    + ` Load context_search for keywords or context_read for lines via load_tools if needed. Use seq ${seq}.]\n`
    + chars.slice(0, 384).join('') + '\n[… omitted …]\n' + chars.slice(-192).join('')
}

// The page limits in a saved preview can differ from the current deployment.
function isPreview(text: string, original: SessionEvent<'tool/result'>) {
  const first = original.data.message.content[0]
  if (first?.type !== 'text') return false
  const legacy = previewText(original.seq, first.text)
  if (text === legacy) return true
  const prefix = legacy.slice(0, legacy.indexOf(' Load'))
  if (!text.startsWith(prefix)) return false
  const hint = /^ Estimated (\d+) tokens\. Read (\d+) pages at ([1-9]\d*) code points, search up to ([1-9]\d*) hits\/page\./u
  const match = hint.exec(text.slice(prefix.length))
  if (!match) return false
  const [saved, tokens, pages, chars, hits] = match
  const limit = Number(chars)
  return Number.isSafeInteger(limit) && limit >= 256 && Number.isSafeInteger(Number(hits))
    && String(estimateMessage(original.data.message)) === tokens
    && String(resultSize(first.text, limit).readPages) === pages
    && text.replace(saved, '') === legacy
}

type RecordEvent = SessionEvent<'tool/result' | 'user/message'>
type View = 'full' | 'hidden' | 'preview' | 'matches'

function messageOf(event: RecordEvent) {
  return event.type === 'tool/result' ? event.data.message : event.data
}

function foldedContent(event: RecordEvent) {
  return event.type === 'tool/result' ? [{ type: 'text' as const, text: marker(event.seq) }] : reference(event)
}

function toolView(original: SessionEvent<'tool/result'>, node: SessionEvent<'tool/result'>, config: ResolvedToolRecallConfig): View | undefined {
  const { message } = node.data
  const block = message.content[0]
  const first = original.data.message.content[0]
  if (message.content.length !== 1 || block?.type !== 'text' || first?.type !== 'text'
    || !isDeepStrictEqual(node.data, { ...original.data, message: { ...original.data.message, content: message.content } })) return
  const { text } = block
  if (text === first.text) return 'full'
  if (text === marker(original.seq) || text === legacyMarker(original.seq)) return 'hidden'
  if (text.startsWith('[Read preview #') && isPreview(text, original)) return 'preview'
  const selection = readSelection(original)
  if (selection && text === selectedText(original.seq, first.text, selection, config)) return 'matches'
}

function inputView(original: SessionEvent<'user/message'>, node: SessionEvent<'user/message'>): View | undefined {
  if (!foldable(original.data.source.kind) || !isDeepStrictEqual(original.data.source, node.data.source)) return
  if (isDeepStrictEqual(original.data.content, node.data.content)) return 'full'
  if (isDeepStrictEqual(reference(original), node.data.content)
    && estimateMessage(node.data) < estimateMessage(original.data)) return 'hidden'
}

// Follow only visible single-node replacements. Each link must pay for its immediate predecessor.
function trace(session: Session, events: readonly SessionEvent[], current: RecordEvent, config: ResolvedToolRecallConfig) {
  let original = current
  const chain: RecordEvent[] = []
  while (original.surfaceOp !== 'append') {
    const op = original.surfaceOp
    const price = events[original.seq - 1]
    const previous = events[op.startSeq]
    if (op.startSeq !== op.endSeq || !session.isOwnSeq(op.startSeq) || op.startSeq >= original.seq
      || original.sourceEventSeqs?.length !== 1 || original.sourceEventSeqs[0] !== op.startSeq
      || previous?.type !== original.type || price?.type !== 'compaction/prune'
      || price.data.shadowedSeqs.length !== 1 || price.data.shadowedSeqs[0] !== previous.seq
      || price.data.shadowedRange.start !== previous.seq || price.data.shadowedRange.end !== previous.seq
      || price.data.shadowedTokenCount !== estimateMessage(messageOf(previous))
      || session.deriveEventMessage(original) !== messageOf(original)
      || (original.type === 'user/message' && original.data.id === messageOf(previous).id)) return
    chain.push(original)
    original = previous
  }
  if (session.deriveEventMessage(original) !== messageOf(original)) return
  let view: View = 'full'
  for (const node of chain.reverse()) {
    const next = original.type === 'tool/result' && node.type === 'tool/result'
      ? toolView(original, node, config)
      : original.type === 'user/message' && node.type === 'user/message' ? inputView(original, node) : undefined
    if (!next || (next === 'full') === (view === 'full')) return
    view = next
  }
  return { event: original, current, view, hidden: view !== 'full' }
}

/**
 * Verify each visible replacement chain against its local original before exposing text.
 * @param session - Live owner of the supplied snapshot.
 * @param events - Contiguous durable Session events.
 * @param signal - Cancellation of the requesting tool.
 * @param config - Read selection limits.
 * @returns Visible context indexed by original sequence, newest first.
 */
export function* results(
  session: Session, events: readonly SessionEvent[], signal: AbortSignal, config: ResolvedToolRecallConfig,
): Generator<ContextItem, void, unknown> {
  signal.throwIfAborted()
  if (session.seq !== events.length) {
    throw new RecallError('Session changed during lookup. Retry context_list.', 'RECALL_INVALID_ARGS')
  }
  const records = new Map<number, NonNullable<ReturnType<typeof trace>>>()
  const latest = new Map<string, number>()
  for (const seq of session.surface.nodes) {
    if (!session.isOwnSeq(seq)) continue
    const node = events[seq]
    if (node?.type !== 'tool/result' && node?.type !== 'user/message') continue
    if (node.type === 'user/message') {
      if (!sourceName(node.data.source.kind)) continue
      latest.set(node.data.source.kind, node.seq)
    }
    const record = trace(session, events, node, config)
    if (record) records.set(record.event.seq, record)
  }
  const ended = new Set<string>()
  let summarized = false
  for (let i = events.length - 1; i >= session.inheritedEventCount; i--) {
    signal.throwIfAborted()
    const event = events[i]
    if (event?.type === 'step/end') ended.add(`${event.data.turn}/${event.data.step}`)
    if (event?.type === 'compaction/summary') summarized = true
    const record = records.get(i)
    if (!record) continue
    const original = record.event
    const message = messageOf(original)
    const block = message.content[0]
    if (block?.type !== 'text') continue
    const combined = message.content.length > 1
    // Optional producer plugins extend the source union in the consuming application.
    const sourceKind: string = message.source.kind
    if (combined && (sourceKind !== 'agent-instructions' || message.content.some(part => part.type !== 'text'))) continue
    const text = combined ? extractTextContent(message.content) : block.text
    const tokens = estimateMessage(message)
    const currentTokens = record.hidden ? estimateMessage(messageOf(record.current)) : tokens
    const foldedTokens = estimateMessage({ ...message, content: foldedContent(original) })
    const common = { ...record, text, tokens, currentTokens, foldedTokens }
    if (original.type === 'tool/result') {
      const { turn, step } = original.data
      const source = original.sourceEventSeqs?.[0]
      if (source === undefined || !session.isOwnSeq(source) || !ended.has(`${turn}/${step}`)) continue
      const name = eligibleCall(original, events[source])
      if (name) yield { ...common, name, source: 'tool' as const, manageable: record.hidden || tokens > foldedTokens }
    } else {
      const name = sourceKind
      if (!sourceName(name)) continue
      const manageable = foldable(name) && !(summarized && name === 'memory-baseline')
        && latest.get(name) === record.current.seq && tokens > foldedTokens
      yield { ...common, name, source: name, manageable }
    }
  }
}

type InputSource = Exclude<typeof contextSources[number], 'tool'>

/** A current surface node paired with its original, verified local message. */
export type ContextItem = NonNullable<ReturnType<typeof trace>> & {
  text: string
  tokens: number
  currentTokens: number
  foldedTokens: number
  manageable: boolean
} & ({ source: 'tool'; name: string } | { source: InputSource; name: InputSource })

function replacementInputs(current: RecordEvent, original: RecordEvent, content: { type: 'text'; text: string }[]): SessionEventInput[] {
  const { seq } = current
  const opts = { surfaceOp: { op: 'replace' as const, startSeq: seq, endSeq: seq }, sourceEventSeqs: [seq] }
  const price: SessionEventInput = ['compaction/prune', {
    shadowedRange: { start: seq, end: seq }, shadowedSeqs: [seq], shadowedTokenCount: estimateMessage(messageOf(current)),
  }]
  if (original.type === 'user/message') {
    return [price, ['user/message', createUserMessage({ source: original.data.source, content }), opts]]
  }
  const message = { ...original.data.message, content }
  return [price, ['tool/result', { ...original.data, message }, opts]]
}

/**
 * Fold or restore a selection only while every selected node remains manageable and visible.
 * @param session - Owning Session.
 * @param items - Validated entries from a single current snapshot.
 * @param hide - Fold when true, restore otherwise.
 * @returns Net estimated savings after one atomic append.
 */
export function changeView(session: Session, items: ContextItem[], hide: boolean): number {
  const inputs: SessionEventInput[] = []
  let saved = 0
  for (const item of items) {
    if (!item.manageable || !session.surface.nodes.includes(item.current.seq)) {
      throw new RecallError('Context protected or changed. Retry context_list.', 'RECALL_INVALID_ARGS')
    }
    if (item.hidden === hide) continue
    const content = hide ? foldedContent(item.event) : [{ type: 'text' as const, text: item.text }]
    inputs.push(...replacementInputs(item.current, item.event, content))
    saved += item.currentTokens - (hide ? item.foldedTokens : item.tokens)
  }
  if (inputs.length) session.append(inputs)
  return saved
}

/**
 * Record the pruning cost and replacement together at the original result position.
 * @param session - Owning Session.
 * @param event - Eligible original result.
 * @param replacement - Text retained for later requests.
 * @returns Estimated message tokens saved by the atomic replacement.
 */
export function replaceResult(session: Session, event: SessionEvent<'tool/result'>, replacement: string): number {
  const content = [{ type: 'text' as const, text: replacement }]
  const saved = estimateMessage(event.data.message) - estimateMessage({ ...event.data.message, content })
  if (saved <= 0 && replacement === marker(event.seq)) throw new RecallError('Result is too small to reduce its message size.', 'RECALL_INVALID_ARGS')
  session.append(replacementInputs(event, event, content))
  return saved
}
