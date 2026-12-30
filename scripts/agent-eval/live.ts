/** One isolated task on an explicitly supplied Chat Completions route. */
import { Buffer } from 'node:buffer'
import { projectToolUpdates, ToolCallId, type GenerateOptions, type StreamChunk, type TokenUsage } from '@deepseek-ai/dsh-llm'
import { z } from 'zod'
import type { Decide, LiveOptions, LiveUsage } from './types.ts'

const count = z.int().nonnegative()
const metering = z.object({
  model: z.string().trim().min(1).catch(''),
  usage: z.object({
    prompt_tokens: count.positive(),
    completion_tokens: count,
    total_tokens: count.optional(),
    prompt_cache_hit_tokens: count.optional(),
    prompt_tokens_details: z.object({ cached_tokens: count.optional() }).nullish(),
  }),
})
const choice = z.object({
  finish_reason: z.enum(['stop', 'tool_calls', 'length']),
  message: z.object({
    content: z.string().nullish(),
    tool_calls: z.array(z.object({
      id: z.string().min(1),
      type: z.literal('function'),
      function: z.object({ name: z.string().min(1), arguments: z.string() }),
    })).nullish(),
  }),
})
const completion = z.object({ choices: z.tuple([choice]) })

/**
 * Compare complete request bodies at a fixed model label and output limit.
 * @param request - Adapter input with the active declarations and conversation.
 * @returns UTF-8 bytes using the live serializer, excluding HTTP headers.
 */
export function comparisonBytes(request: GenerateOptions): number {
  return Buffer.byteLength(requestBody(request, 'comparison', 4096))
}

function requestBody(request: GenerateOptions, model: string, maxTokens: number): string {
  const { messages, tools } = projectToolUpdates(request.messages, request.tools, undefined)
  const history = messages.map((message) => {
    const text: string[] = []
    const calls = []
    for (const block of message.content) {
      if (block.type === 'text') text.push(block.text)
      else if (block.type === 'tool-call' && message.role === 'assistant') {
        calls.push({ id: block.id, type: 'function', function: { name: block.name, arguments: block.arguments } })
      } else if (block.type !== 'reasoning') {
        throw new Error('Unsupported live input block')
      }
    }
    return {
      role: message.role,
      content: text.join('\n\n'),
      tool_call_id: message.role === 'tool' ? message.toolCallId : undefined,
      tool_calls: calls.length ? calls : undefined,
    }
  })
  return JSON.stringify({
    model,
    reasoning_effort: 'low',
    max_tokens: maxTokens,
    messages: request.system ? [{ role: 'system', content: request.system }, ...history] : history,
    tools: tools?.length ? tools.map(({ name, description, parameters }) => ({
      type: 'function', function: { name, description, parameters },
    })) : undefined,
    temperature: request.temperature,
    stop: request.stop,
  })
}

function chunks(data: unknown, usage: TokenUsage): StreamChunk[] {
  const result = completion.safeParse(data)
  if (!result.success) throw new Error('Invalid live completion')
  const [{ message, finish_reason: reason }] = result.data.choices
  const calls = message.tool_calls ?? []
  // BlockAssembler keeps the partial text and drops tool calls on a max-tokens finish.
  if ((reason === 'tool_calls' && !calls.length) || (reason === 'stop' && calls.length) ||
    new Set(calls.map(call => call.id)).size !== calls.length) {
    throw new Error('Invalid live tool calls')
  }
  const output: StreamChunk[] = []
  if (message.content) output.push({ type: 'text-delta', index: 0, text: message.content })
  for (const call of calls) {
    output.push({
      type: 'tool-call-delta', index: output.length, id: ToolCallId(call.id),
      name: call.function.name, argumentsDelta: call.function.arguments,
    })
  }
  output.push({ type: 'usage', usage })
  const kind = reason === 'tool_calls' ? 'tool-calls' : reason === 'length' ? 'max-tokens' : 'stop'
  output.push({ type: 'finish', reason: { kind } })
  return output
}

// Compare decimal prices and the ceiling in common integer units, including sub-cent budgets.
function decimal(value: number) {
  const [mantissa = '', exponent = '0'] = value.toString().split('e')
  const [whole = '', fraction = ''] = mantissa.split('.')
  return { coefficient: BigInt(whole + fraction), scale: fraction.length - Number(exponent) }
}

/** A local limit prevented the next billable request. */
export class LiveBudgetError extends Error {}

/**
 * Reserve one request at a time, charging retries against the same task limit.
 * The endpoint must enforce the supplied input ceiling and include reasoning in billed output.
 * @param options - Full HTTPS URL, explicit credentials, limits and per-million rates.
 * @param ledger - Shared integer charges for sequential tasks with identical prices and budget.
 * @param requestLimit - Total reservations allowed for this task, including retries.
 * @returns A task-local decision function and cumulative charges, unknown while unsettled.
 */
export function createLiveModel(options: LiveOptions, ledger = { charged: 0n }, requestLimit: 8 | 16 = 8): {
  decide: Decide
  usage: () => LiveUsage
  servedModel: () => string | undefined
} {
  let servedModel: string | undefined
  const { endpoint, model, apiKey, budget, inputPrice, outputPrice, maxInputTokens, maxOutputTokens } = options
  const send = options.fetch ?? fetch
  const url = URL.parse(endpoint)
  if (!url || url.protocol !== 'https:' || url.username || url.password || url.hash || url.search ||
    !model.trim() || !apiKey.trim() || /[\r\n]/.test(apiKey)) {
    throw new Error('Live evaluation requires an explicit HTTPS endpoint, model and API key')
  }
  if (![inputPrice, outputPrice, budget].every(value => Number.isFinite(value) && value > 0) ||
    ![maxInputTokens, maxOutputTokens].every(value =>
      Number.isSafeInteger(value) && value > 0 && value <= Number.MAX_SAFE_INTEGER / requestLimit)) {
    throw new Error('Invalid live budget, prices or token limits')
  }
  const input = decimal(inputPrice)
  const output = decimal(outputPrice)
  const limit = decimal(budget)
  const scale = Math.max(input.scale + 6, output.scale + 6, limit.scale)
  const inputRate = input.coefficient * 10n ** BigInt(scale - input.scale - 6)
  const outputRate = output.coefficient * 10n ** BigInt(scale - output.scale - 6)
  const ceiling = limit.coefficient * 10n ** BigInt(scale - limit.scale)
  const price = (prompt: number, generated: number) => BigInt(prompt) * inputRate + BigInt(generated) * outputRate
  let spent = 0n
  let attempts = 0
  let inputTokens = 0
  let outputTokens = 0
  let cacheReadTokens: number | null = 0
  let unsettled = false

  const decide: Decide = async ({ request, signal }) => {
    if (unsettled) throw new Error('Live usage unresolved')
    const abort = request.signal ? AbortSignal.any([signal, request.signal]) : signal
    if (abort.aborted) throw new Error('Live request cancelled')
    const maxTokens = Math.min(maxOutputTokens, request.maxTokens ?? maxOutputTokens)
    if (!Number.isSafeInteger(maxTokens) || maxTokens <= 0 || attempts >= requestLimit ||
      ledger.charged + price(maxInputTokens, maxTokens) > ceiling) throw new LiveBudgetError('Live budget exhausted')
    const body = requestBody(request, model, maxTokens)
    if (Buffer.byteLength(body) > maxInputTokens) throw new LiveBudgetError('Live input budget exhausted')

    attempts++
    unsettled = true
    let data: unknown
    try {
      const response = await send(endpoint, {
        method: 'POST', redirect: 'error', signal: abort, body,
        headers: { Authorization: `Bearer ${apiKey}`, 'Content-Type': 'application/json' },
      })
      if (!response.ok) throw new Error('Live HTTP failure')
      data = await response.json()
    } catch {
      throw new Error('Live transport failed with unresolved usage')
    }
    const parsed = metering.safeParse(data)
    if (!parsed.success) throw new Error('Live usage missing or invalid')
    servedModel = parsed.data.model || undefined
    const usage = parsed.data.usage
    const { prompt_tokens: prompt, completion_tokens: generated, total_tokens: total } = usage
    const cached = usage.prompt_cache_hit_tokens ?? usage.prompt_tokens_details?.cached_tokens
    if (prompt > maxInputTokens || generated > maxTokens || (cached !== undefined && cached > prompt) ||
      (total !== undefined && total !== prompt + generated)) throw new Error('Live usage outside agreed limits')
    const charge = price(prompt, generated)
    ledger.charged += charge
    spent += charge
    inputTokens += prompt
    cacheReadTokens = cached === undefined || cacheReadTokens === null ? null : cacheReadTokens + cached
    outputTokens += generated
    unsettled = false
    return chunks(data, {
      inputTokens: prompt, outputTokens: generated, totalTokens: prompt + generated,
      ...(cached === undefined ? {} : { cacheReadTokens: cached }),
    })
  }
  return {
    decide,
    servedModel: () => servedModel,
    usage: () => unsettled
      ? { inputTokens: null, outputTokens: null, cost: null }
      : { inputTokens, outputTokens, cacheReadTokens, cost: Number(`${spent}e${-scale}`) },
  }
}
