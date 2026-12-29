/** Session-based scoring for tool generation, shared by scripted and provider runs. */
import type { Context } from '@deepseek-ai/cordis'
import A2UIService, { foldA2UISurfaces, type A2UIProjectedSurface } from '@deepseek-ai/dsh-a2ui'
import { mountAgentLoopTestDependencies, mountAgentLoopTestHarness } from '@deepseek-ai/dsh-agent-loop-testkit'
import { brandString } from '@deepseek-ai/dsh-brand'
import { createUserMessage } from '@deepseek-ai/dsh-llm'
import type { SessionId } from '@deepseek-ai/dsh-session'
import { evaluateDynamicValue } from '@deepseek-ai/dsh-util-a2ui-protocol'
import { expect } from 'vitest'
import * as tools from '../src/index.ts'
import { calculations, samples } from './quality-cases.ts'

interface Task {
  prompt: string
  followup?: string
  accepts: (surface: A2UIProjectedSurface) => boolean
}

function matches(value: unknown, expected: unknown): boolean {
  if (Array.isArray(expected)) {
    return Array.isArray(value) && expected.length === value.length
      && expected.every((entry, index) => matches(value[index], entry))
  }
  if (expected === null || typeof expected !== 'object') return value === expected
  if (value === null || typeof value !== 'object') return false
  return Object.entries(expected).every(([key, entry]) =>
    Object.hasOwn(value, key) && matches(Reflect.get(value, key), entry))
}

const products = ' Use product records Tea at 12 and Coffee at 25. Keys item and price, headings Product and Price.'
const extra: Record<string, string> = {
  Chart: ' Use labels Mon and Tue and numeric value fields.',
  Table: products,
  NumberField: ' Bind to /qty.',
  Slider: ' Bind to /volume.',
  TextField: ' Label Name.',
  CheckBox: ' Label Consent.',
  Switch: ' Label Alerts.',
  Metric: ' Label Requests.',
}

/** The same display, edit, calculation and corrective tasks run in independent Sessions. */
export const tasks: Task[] = samples.map((sample) => {
  const type = sample.tree.type
  const prompt = sample.update
    ? type === 'Metric' ? 'Show a Metric bound to /count with count 1 and unit "items" in dataModel.' : 'Show Ready as Text.'
    : sample.prompt + ' Use ' + type + '.' + (extra[type] ?? '')
  return {
    prompt,
    ...(sample.update ? { followup: 'Use update_ui on the same surface. ' + sample.prompt } : {}),
    accepts(surface) {
      const { components, ...expected } = sample.expected
      return matches(surface, expected)
        && Array.isArray(components) && components.every(component =>
        surface.components.some(node => matches(node, component)))
    },
  }
})

for (const [prompt, call, operand, first, second] of calculations) {
  tasks.push({
    prompt: prompt + '. Use NumberField bound to /quantity, initially 4, and a Metric calculated with ' + call + ' and ' + String(operand) + '.',
    accepts(surface) {
      const value = surface.components.find(node => node.type === 'Metric')?.props?.['value']
      if (!value || typeof value !== 'object' || Array.isArray(value) || value['call'] !== call) return false
      const args = value['args']
      if (!Array.isArray(args) || args.length !== 2 || args[1] !== operand) return false
      const input: unknown = args[0]
      if (!input || typeof input !== 'object' || !('path' in input) || input.path !== '/quantity') return false
      const expression = { call, args: [{ path: input.path }, operand] }
      return surface.components.some(node => node.type === 'NumberField' && node.props?.['bind'] === '/quantity')
        && evaluateDynamicValue(expression, surface.dataModel) === first
        && evaluateDynamicValue(expression, { quantity: 10 }) === second
    },
  })
}

tasks.push({
  prompt: 'Correct the unsupported DataGrid component by displaying Ready with a Text component.',
  accepts: surface => surface.components.some(node => node.type === 'Text' && node.props?.['text'] === 'Ready'),
}, {
  prompt: 'Repair a Table using unsupported headers and data. Display one price of 12 with field price.',
  accepts: surface => surface.components.some(node => node.type === 'Table'
    && matches(node.props, { columns: [{ key: 'price' }], rows: [{ price: 12 }] })),
})

/** Mount the real registry, projection, prompt and loop around a caller-selected provider. */
export async function generationHarness(ctx: Context) {
  await mountAgentLoopTestDependencies(ctx)
  await ctx.plugin(A2UIService)
  await ctx.plugin(tools, { maxWaitTimeoutSeconds: 1 })
  await mountAgentLoopTestHarness(ctx)
}

/** Score committed events without relying on the assistant's success statement. */
export async function measure(ctx: Context, task: Task, provider: string, model: string, index: number) {
  const agent = await ctx.agentLoop.create(brandString<SessionId>('a2ui-test-' + String(index)), { provider, model })
  const start = performance.now()
  const send = async (text: string) => {
    agent.followup(createUserMessage({ content: [{ type: 'text', text }], source: { kind: 'user' } }))
    await agent.whenIdle()
  }
  await send('Use render_ui once without waiting for actions. ' + task.prompt)
  const initial = ctx.a2ui.listSurfaces(agent.session)[0]
  const initialEventCount = agent.session.snapshotEvents().length
  if (task.followup && initial) await send(task.followup)
  const elapsedMs = Math.round(performance.now() - start)
  const events = agent.session.snapshotEvents()
  const replayed = foldA2UISurfaces(events).surfaces
  expect(replayed).toEqual(ctx.a2ui.listSurfaces(agent.session))
  const surface = replayed[0]
  const calls = events.filter(event => event.type === 'tool/call')
    .filter(event => event.data.name === 'render_ui' || event.data.name === 'update_ui')
  const ids = new Set(calls.map(event => event.data.callId))
  const results = events.filter(event => event.type === 'tool/result')
    .filter(event => ids.has(event.data.message.toolCallId))
  const failures = results.filter(event => event.data.message.isError).length
  const lastCall = calls.at(-1)
  const finalWriteSucceeded = lastCall !== undefined && results.some(event =>
    event.data.message.toolCallId === lastCall.data.callId && !event.data.message.isError)
  const messages = events.filter(event => event.type === 'assistant/message')
  const usage = messages.flatMap(event => event.data.usage ? [event.data.usage] : [])
  const passed = finalWriteSucceeded && replayed.length === 1 && surface !== undefined && surface.status !== 'closed'
    && (!task.followup || (surface.surfaceId === initial?.surfaceId && events.slice(initialEventCount).some(event =>
      event.type === 'a2ui/update' && event.data.callId === lastCall.data.callId && event.data.surfaceId === surface.surfaceId)))
    && task.accepts(surface)
  const retries = Math.max(0, calls.length - (task.followup ? 2 : 1))
  return {
    index, elapsedMs, calls: calls.length, failures, retries, passed,
    firstPass: passed && retries === 0 && failures === 0,
    oneRepair: passed && retries <= 1 && failures <= 1,
    inputTokens: usage.length === messages.length && usage.length > 0
      ? usage.reduce((sum, u) => sum + u.inputTokens + (u.cacheReadTokens ?? 0) + (u.cacheWriteTokens ?? 0), 0) : null,
    outputTokens: usage.length === messages.length && usage.length > 0
      ? usage.reduce((sum, u) => sum + u.outputTokens, 0) : null,
  }
}
