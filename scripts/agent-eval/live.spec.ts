/** Offline checks for request isolation, accounting and cancellation. */
import { existsSync } from 'node:fs'
import { BlockAssembler, createAssistantMessage, createToolResultMessage, ToolCallId } from '@deepseek-ai/dsh-llm'
import { expect, it, vi } from 'vitest'
import { z } from 'zod'
import { makeCase } from './cases.ts'
import { runHost } from './host.ts'
import { createLiveModel, LiveBudgetError } from './live.ts'
import type { DecisionInput, LiveOptions } from './types.ts'

const input: DecisionInput = {
  phase: 0, signal: new AbortController().signal,
  request: { provider: 'fixture', model: 'ignored', messages: [{ role: 'user', content: [{ type: 'text', text: 'question' }] }] },
}
const usage = { prompt_tokens: 100, completion_tokens: 10, prompt_tokens_details: { cached_tokens: 20 } }
const success = { usage, choices: [{ finish_reason: 'stop', message: { content: 'reply' } }] }
function options(send: typeof fetch): LiveOptions {
  return {
    model: 'approved', endpoint: 'https://example.invalid/v1/chat/completions', apiKey: 'fake-key',
    budget: 0.01, inputPrice: 1, outputPrice: 2, maxInputTokens: 1000, maxOutputTokens: 100, fetch: send,
  }
}

const built = existsSync(new URL('../../packages/boot/app-boot/lib/index.js', import.meta.url))

it.each([null, '', '  ', 'served'])('keeps valid usage separate from response model %s', async (model) => {
  const live = createLiveModel(options(async () => Response.json({ ...success, model })))
  await live.decide(input)
  expect(live.servedModel()).toBe(model === 'served' ? model : undefined)
  expect(live.usage().cost).toBe(0.00012)
})

it.skipIf(!built)('sends only summaries before the selected skill returns through the live route', { timeout: 90_000 }, async () => {
  const scenario = makeCase('T21', 'development', 17)
  const send: typeof fetch = async (_url, init) => {
    if (typeof init?.body !== 'string') throw new Error('Missing request body')
    const { messages, tools } = z.object({
      messages: z.array(z.object({ role: z.string(), content: z.string() })),
      tools: z.array(z.object({ function: z.object({ name: z.string() }) })),
    }).parse(JSON.parse(init.body))
    const result = messages.find(message => message.role === 'tool')
    if (result) {
      const content = /code=(\w+)/u.exec(result.content)?.[1]
      return Response.json({ usage, choices: [{ finish_reason: 'stop', message: { content } }] })
    }
    expect(tools.map(tool => tool.function.name)).toContain('skill')
    expect(init.body).not.toContain('code=')
    const text = messages.map(message => message.content).join('\n')
    const name = /- `([\w-]+)`: 适用于正式环境的发布验收。/u.exec(text)?.[1]
    const call = { id: 'chosen', type: 'function', function: { name: 'skill', arguments: JSON.stringify({ name }) } }
    return Response.json({ usage, choices: [{ finish_reason: 'tool_calls', message: { tool_calls: [call] } }] })
  }
  const live = createLiveModel({ ...options(send), budget: 1, maxInputTokens: 128_000 })
  const result = await runHost({ scenario, variant: 'D', decide: live.decide, signal: AbortSignal.timeout(60_000) })
  expect(scenario.grade(result)).toEqual({ pass: true, reasons: [] })
  const evidence = result.skillEvidence!
  for (const change of [
    { declared: false }, { initialText: '' }, { initialText: evidence.initialText + result.answers.join('') },
    { calls: [] }, { calls: ['{"name":"wrong"}'] }, { calls: [...evidence.calls, ...evidence.calls] },
  ]) {
    expect(scenario.grade({ ...result, skillEvidence: { ...evidence, ...change } }).pass).toBe(false)
  }
  expect(scenario.grade({ ...result, tools: [] }).pass).toBe(false)
})

it.skipIf(!built)('answers T01 from the actual read result through the live route', { timeout: 90_000 }, async () => {
  const scenario = makeCase('T01', 'development', 17)
  const call = { id: 'lookup', type: 'function', function: { name: 'read', arguments: '{"file_path":"deploy.log"}' } }
  const requests: string[] = []
  const send: typeof fetch = async (_url, init) => {
    if (typeof init?.body !== 'string') throw new Error('Missing request body')
    requests.push(init.body)
    if (requests.length === 1) {
      return Response.json({ usage, choices: [{ finish_reason: 'tool_calls', message: { content: null, tool_calls: [call] } }] })
    }
    const { messages } = z.object({
      messages: z.array(z.object({ role: z.string(), content: z.string(), tool_call_id: z.string().optional() })),
    }).parse(JSON.parse(init.body))
    const result = messages.find(message => message.role === 'tool' && message.tool_call_id === call.id)
    const match = /^(\d+): ACTIVE release=(\w+)$/mu.exec(result?.content ?? '')
    const content = match ? JSON.stringify({ line: Number(match[1]), release: match[2] }) : 'Missing read result'
    return Response.json({ usage, choices: [{ finish_reason: 'stop', message: { content } }] })
  }
  const live = createLiveModel({ ...options(send), budget: 1, maxInputTokens: 128_000 })
  const result = await runHost({ scenario, variant: 'D', decide: live.decide, signal: AbortSignal.timeout(60_000) })
  expect(result).toMatchObject({
    requests: 2, changes: [], tools: [{ name: 'read', error: false }], inputTokens: 200, outputTokens: 20,
  })
  const first = z.object({ tools: z.array(z.object({ function: z.object({ name: z.string() }) })) }).parse(JSON.parse(requests[0]!))
  expect(first.tools.map(tool => tool.function.name)).toContain('read')
  const next = z.object({ messages: z.array(z.unknown()) }).parse(JSON.parse(requests[1]!))
  expect(next.messages).toContainEqual(expect.objectContaining({ role: 'assistant', tool_calls: [call] }))
  expect(scenario.grade(result)).toEqual({ pass: true, reasons: [] })
  expect(live.usage().cost).toBe(0.00024)
})

it.skipIf(!built)('charges truncated calls and ends the turn without dispatching them', { timeout: 90_000 }, async () => {
  const scenario = makeCase('T01', 'development', 17)
  const call = { id: 'partial', type: 'function', function: { name: 'read', arguments: '{"file_path":' } }
  const send: typeof fetch = async () => Response.json({
    usage, choices: [{ finish_reason: 'length', message: { content: 'partial answer', tool_calls: [call] } }],
  })
  const live = createLiveModel({ ...options(send), budget: 1, maxInputTokens: 128_000 })
  const result = await runHost({ scenario, variant: 'D', decide: live.decide, signal: AbortSignal.timeout(60_000) })
  expect(result).toMatchObject({ requests: 1, answers: ['partial answer'], changes: [], tools: [] })
  expect(scenario.grade(result).pass).toBe(false)
  expect(live.usage().cost).toBe(0.00012)
})

it('round-trips tool ids and raw arguments through the harness assembler and sends only projected fields', async () => {
  const call = { id: 'first', type: 'function', function: { name: 'read', arguments: '{"path":"a"}' } }
  const send = vi.fn<typeof fetch>().mockResolvedValueOnce(Response.json({
    usage, choices: [{ finish_reason: 'tool_calls', message: { content: null, tool_calls: [call] } }],
  })).mockResolvedValueOnce(Response.json(success))
  const config = options(send)
  const live = createLiveModel(config)
  const tool = { name: 'read', description: 'Read', parameters: { type: 'object' } }
  const request = { ...input.request, tools: [tool], answer: 'hidden', maxTokens: 50 }
  const assembler = new BlockAssembler()
  for (const chunk of await live.decide({ ...input, request })) assembler.push(chunk)
  expect(assembler.finish).toEqual({ kind: 'tool-calls' })
  expect(assembler.usage?.cacheReadTokens).toBe(20)
  expect(assembler.blocks()).toEqual([{ type: 'tool-call', id: 'first', ...call.function }])
  const assistant = createAssistantMessage({ source: { provider: 'fixture', model: 'approved' }, content: assembler.blocks() })
  const result = createToolResultMessage({ callId: ToolCallId('first'), content: [{ type: 'text', text: 'value' }], isError: false })
  const chunks = await live.decide({ ...input, request: { ...request, messages: [assistant, result] } })
  expect(chunks.at(-1)).toEqual({ type: 'finish', reason: { kind: 'stop' } })
  const [url, init] = send.mock.calls[1]!
  expect(url).toBe(config.endpoint)
  expect(init?.redirect).toBe('error')
  if (typeof init?.body !== 'string') throw new Error('Missing JSON request')
  expect(JSON.parse(init.body)).toEqual({
    model: 'approved', max_tokens: 50, reasoning_effort: 'low',
    tools: [{ type: 'function', function: tool }],
    messages: [
      { role: 'assistant', content: '', tool_calls: [call] },
      { role: 'tool', content: 'value', tool_call_id: 'first' },
    ],
  })
  expect(live.usage()).toEqual({ inputTokens: 200, outputTokens: 20, cacheReadTokens: 40, cost: 0.00024 })
})

it('requires explicit credentials, HTTPS, positive rates and safe limits before dispatch', () => {
  const send = vi.fn<typeof fetch>()
  for (const invalid of [
    { apiKey: ' ' }, { model: '' }, { endpoint: 'http://example.invalid' }, { endpoint: 'https://user@example.invalid' },
    { budget: Infinity }, { inputPrice: 0 }, { outputPrice: NaN }, { maxInputTokens: -1 }, { maxOutputTokens: 0.5 },
  ]) expect(() => createLiveModel({ ...options(send), ...invalid })).toThrow()
  expect(send).not.toHaveBeenCalled()
})

it('charges previous tasks before reserving the next task', async () => {
  const send = vi.fn<typeof fetch>(async () => Response.json(success))
  const ledger = { charged: 0n }
  const config = { ...options(send), budget: 0.0013199999999999998 }
  await createLiveModel(config, ledger).decide(input)
  await expect(createLiveModel(config, ledger).decide(input)).rejects.toThrow(LiveBudgetError)
  expect(send).toHaveBeenCalledTimes(1)
})

it('reserves the full upper bound before dispatch and settles exact decimal prices', async () => {
  const send = vi.fn<typeof fetch>(async () => Response.json(success))
  const live = createLiveModel({ ...options(send), budget: 0.00132 })
  await live.decide(input)
  await live.decide(input)
  await expect(live.decide(input)).rejects.toThrow(LiveBudgetError)
  expect(send).toHaveBeenCalledTimes(2)
  expect(live.usage().cost).toBe(0.00024)
  const small = createLiveModel({ ...options(send), budget: 0.0011999999999999997 })
  await expect(small.decide(input)).rejects.toThrow(LiveBudgetError)
  const oversized = { ...input.request, system: '汉'.repeat(400) }
  await expect(createLiveModel(options(send)).decide({ ...input, request: oversized })).rejects.toThrow(LiveBudgetError)
  expect(send).toHaveBeenCalledTimes(2)
})

it('charges malformed completions and counts every retry including failed attempts', async () => {
  const send = vi.fn<typeof fetch>(async () => Response.json({ usage, choices: [] }))
  const live = createLiveModel(options(send))
  for (let attempt = 0; attempt < 8; attempt++) await expect(live.decide(input)).rejects.toThrow('Invalid live completion')
  await expect(live.decide(input)).rejects.toThrow(LiveBudgetError)
  expect(send).toHaveBeenCalledTimes(8)
  expect(live.usage().cost).toBe(0.00096)
})

it('blocks further spending on missing, inconsistent or excessive usage and redacts transport failures', async () => {
  for (const reply of [
    {}, { usage: { ...usage, prompt_tokens: 1001 } }, { usage: { ...usage, completion_tokens: 101 } },
    { usage: { ...usage, total_tokens: 1 } }, { usage: { ...usage, completion_tokens: -1 } }, null,
  ]) {
    const send = vi.fn<typeof fetch>(async () => {
      if (!reply) throw new Error('fake-key')
      return Response.json(reply)
    })
    const live = createLiveModel(options(send))
    const failure = /^Live (usage missing or invalid|usage outside agreed limits|transport failed with unresolved usage)$/
    await expect(live.decide(input)).rejects.toThrow(failure)
    expect(live.usage()).toEqual({ inputTokens: null, outputTokens: null, cost: null })
    await expect(live.decide(input)).rejects.toThrow('unresolved')
    expect(send).toHaveBeenCalledTimes(1)
  }
})

it('rejects concurrent spending and observes cancellation before and during a request', async () => {
  const controller = new AbortController()
  const send = vi.fn<typeof fetch>(async (_url, init) => new Promise<Response>((_resolve, reject) => {
    init?.signal?.addEventListener('abort', () => { reject(new Error('cancelled')) })
  }))
  const live = createLiveModel(options(send))
  await expect(live.decide({ ...input, signal: AbortSignal.abort() })).rejects.toThrow('cancelled')
  expect(live.usage().cost).toBe(0)
  const pending = live.decide({ ...input, signal: controller.signal })
  await expect(live.decide(input)).rejects.toThrow('unresolved')
  controller.abort()
  await expect(pending).rejects.toThrow('unresolved')
  expect(send).toHaveBeenCalledTimes(1)
  expect(live.usage().cost).toBeNull()
})
