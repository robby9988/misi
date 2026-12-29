/** Keyless loop replay checks scoring against actual committed tool outcomes. */
import { Context } from '@deepseek-ai/cordis'
import { brandString } from '@deepseek-ai/dsh-brand'
import { LlmAdapter, type StreamChunk, type ToolCallId } from '@deepseek-ai/dsh-llm'
import { expect, it, onTestFinished } from 'vitest'
import { generationHarness, measure, tasks } from './generation.ts'
import { samples, calculations } from './quality-cases.ts'

class Scripted extends LlmAdapter {
  constructor(private readonly responses: Array<{ name: string; args: object } | undefined>) {
    super()
  }

  override resolveModel(provider: string, model: string) {
    return Promise.resolve({ provider, id: model, name: model, context: { contextWindow: 100_000 } })
  }

  override async * stream(): AsyncIterable<StreamChunk> {
    const response = this.responses.shift()
    yield { type: 'block-start', index: 0, blockType: response ? 'tool-call' : 'text' }
    yield { type: 'block-end', index: 0, block: response
      ? { type: 'tool-call', id: brandString<ToolCallId>('call-' + String(this.responses.length)),
        name: response.name, arguments: JSON.stringify(response.args) }
      : { type: 'text', text: 'Done.' } }
    yield { type: 'usage', usage: { inputTokens: 10, cacheReadTokens: 3, outputTokens: 5 } }
    yield { type: 'finish', reason: { kind: response ? 'tool-calls' : 'stop' } }
  }
}

const render = (tree: object, dataModel = {}) => ({
  name: 'render_ui', args: { surfaceId: 'panel', title: 'Panel', tree, dataModel },
})

it('scores every fixture including corrective calls and rejects a false success', async () => {
  const ctx = new Context()
  onTestFinished(() => ctx.fiber.dispose())
  await generationHarness(ctx)
  const responses = samples.map(sample => [
    render(sample.tree, sample.dataModel), undefined,
    ...sample.update ? [{ name: 'update_ui', args: { surfaceId: 'panel', ...sample.update } }, undefined] : [],
  ])
  for (const [, call, operand] of calculations) {
    responses.push([render({ type: 'Column', children: [
      { type: 'NumberField', props: { bind: '/quantity' } },
      { type: 'Metric', props: { value: { call, args: [{ path: '/quantity' }, operand] } } },
    ] }, { quantity: 4 }), undefined])
  }
  responses.push(
    [render({ type: 'DataGrid' }), render({ type: 'Text', props: { text: 'Ready' } }), undefined],
    [render({ type: 'Table', props: { headers: [] } }),
      render({ type: 'Table', props: { columns: [{ key: 'price' }], rows: [{ price: 12 }] } }), undefined],
  )
  expect(tasks).toHaveLength(30)
  const adapter = new Scripted(responses.flat())
  onTestFinished(ctx.llm.registerAdapter(['scripted'], adapter))
  for (const [index, task] of tasks.entries()) {
    const score = await measure(ctx, task, 'scripted', 'fixture', index)
    expect(score, task.prompt).toMatchObject({ passed: true, firstPass: index < 28, oneRepair: true })
    expect(score.inputTokens).toBe((score.calls + (task.followup ? 2 : 1)) * 13)
  }
  const first = tasks.at(0)
  if (!first) throw new Error('Missing first task')
  expect(await measure(ctx, first, 'scripted', 'fixture', 30)).toMatchObject({ passed: false, calls: 0 })
}, 60_000)

it('rejects a matching old surface when the final write fails', async () => {
  const ctx = new Context()
  onTestFinished(() => ctx.fiber.dispose())
  await generationHarness(ctx)
  const adapter = new Scripted([
    render({ type: 'Text', props: { text: 'Ready' } }),
    { name: 'update_ui', args: { surfaceId: 'panel', tree: { type: 'Missing' } } },
    undefined,
  ])
  onTestFinished(ctx.llm.registerAdapter(['scripted'], adapter))
  const first = tasks.at(0)
  if (!first) throw new Error('Missing first task')
  expect(await measure(ctx, first, 'scripted', 'fixture', 0)).toMatchObject({
    calls: 2, failures: 1, passed: false, oneRepair: false,
  })
})
