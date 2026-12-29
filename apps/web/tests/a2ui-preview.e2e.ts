/** Keyless browser replay holds a render call between two completed children. */
import { mkdtemp, rm, writeFile } from 'node:fs/promises'
import { tmpdir } from 'node:os'
import { join } from 'node:path'
import { chromium } from 'playwright'
import { expect, it, onTestFinished } from 'vitest'
import { brandString } from '@deepseek-ai/dsh-brand'
import type { ToolCallId } from '@deepseek-ai/dsh-llm'
import type { ReplayOverrideDoc } from '@deepseek-ai/dsh-llm-replay'
import { launchWebScaffold, webSnapshotMode } from './scaffold.ts'
import { connectFreshWorkspace, expandOwningTurnProcess, newEnglishPage } from './support.ts'

it.skipIf(webSnapshotMode() === 'record')('previews a partial render_ui call and settles one interactive surface', async () => {
  const dir = await mkdtemp(join(tmpdir(), 'a2ui-preview-'))
  onTestFinished(() => rm(dir, { recursive: true, force: true }))
  const replayOverride = join(dir, 'replay.override.json')
  const id = brandString<ToolCallId>('preview-test')
  const name = 'render_ui'
  const first = '{"surfaceId":"panel","title":"Review","tree":{"type":"Column","children":[{"type":"Text","props":{"text":"Order total"}}'
  const fields = [
    { type: 'TextField', props: { label: 'Name', bind: '/name' } },
    { type: 'NumberField', props: { label: 'Quantity', bind: '/quantity', min: 1, max: 10 } },
    { type: 'Metric', props: { label: 'Total', value: { call: 'mul', args: [{ path: '/quantity' }, 12] } } },
    { type: 'Button', props: { label: 'Reset quantity' }, action: { kind: 'setData', patches: [{ path: '/quantity', value: 2 }] } },
    { type: 'Text', visible: { call: 'gte', args: [{ path: '/quantity' }, 5] }, props: { text: 'Bulk order' } },
    {
      type: 'List', props: { itemsPath: '/items', newItem: { name: '' }, removable: true, maxItems: 2 },
      children: [{
        type: 'TextField', props: { label: 'Item', bind: './name' },
        checks: [{ condition: { call: 'required', args: [{ path: './name' }] }, message: 'Item required' }],
      }],
    },
    { type: 'Button', props: { label: 'Submit order' }, action: { kind: 'event', name: 'submit' } },
  ]
  const timed = process.env.DSH_A2UI_TIMING === '1'
  const metrics = timed ? Array.from({ length: 128 }, (_, index) =>
    ',' + JSON.stringify({ type: 'Metric', props: { label: 'Region ' + String(index), value: index + 200 } })) : []
  const last = ',' + fields.map(field => JSON.stringify(field)).join(',') + ']},"dataModel":{"name":"Ada","quantity":2,"items":[]}}'
  const replay: ReplayOverrideDoc = [
    { kind: 'chunks', chunks: [
      { type: 'block-start', index: 0, blockType: 'tool-call' },
      { type: 'tool-call-delta', index: 0, id, name, argumentsDelta: first },
      ...metrics.map(argumentsDelta => ({ type: 'tool-call-delta' as const, index: 0, id, argumentsDelta })),
      { type: 'tool-call-delta', index: 0, id, argumentsDelta: last },
      { type: 'block-end', index: 0, block: { type: 'tool-call', id, name, arguments: first + metrics.join('') + last } },
      { type: 'finish', reason: { kind: 'tool-calls' } },
    ] },
    { kind: 'chunks', chunks: [
      { type: 'block-start', index: 0, blockType: 'text' },
      { type: 'block-end', index: 0, block: { type: 'text', text: 'Ready.' } },
      { type: 'finish', reason: { kind: 'stop' } },
    ] },
  ]
  await writeFile(replayOverride, JSON.stringify(replay))
  const scaffold = await launchWebScaffold({
    agentPresets: { default: 'standard' }, replayOverride, replayFixture: join(dir, 'override-only.jsonl'),
    ...(timed ? { paceMs: 12 } : {}),
  })
  onTestFinished(() => scaffold.close())
  const browser = await chromium.launch()
  onTestFinished(() => browser.close())
  const page = await newEnglishPage(browser, 900)
  await page.goto(scaffold.authenticatedUrl, { waitUntil: 'load' })
  await page.waitForSelector('[class*="frame"]')
  await connectFreshWorkspace(page, scaffold.workspaceCwd, 'a2ui-preview')
  const gate = Promise.withResolvers<undefined>()
  if (timed) gate.resolve(undefined)
  let requests = 0
  let started = 0
  const dispose = scaffold.ctx.on('llm/stream', async function* (_options, next) {
    requests++
    for await (const chunk of next()) {
      if (chunk.type === 'tool-call-delta' && chunk.argumentsDelta === first) started = performance.now()
      yield chunk
      if (chunk.type === 'tool-call-delta' && chunk.argumentsDelta === first) await gate.promise
    }
  }, { prepend: true })
  onTestFinished(() => { dispose() })
  const settled = scaffold.whenTurnSettled(60_000)
  const surface = page.locator('[data-a2ui-surface]')
  let previewMs = 0
  let finalMs = 0
  try {
    const input = page.locator('[data-composer-input]').first()
    await input.fill('Show the order form')
    await input.press('Enter')
    const preview = page.locator('[data-a2ui-preview]')
    await preview.waitFor({ state: 'attached', timeout: 15_000 })
    await expandOwningTurnProcess(page, preview)
    await preview.getByText('Order total').waitFor({ timeout: 5000 })
    previewMs = performance.now() - started
    expect(await preview.getAttribute('inert')).not.toBeNull()
    expect(await page.locator('[data-a2ui-surface]').count()).toBe(0)
    gate.resolve(undefined)
    await surface.waitFor({ timeout: 10_000 })
    finalMs = performance.now() - started
  } finally {
    gate.resolve(undefined)
    await settled
  }
  if (timed) {
    expect(await surface.getByText('Region 127').count()).toBe(1)
    console.info(JSON.stringify({ previewMs, finalMs, regions: metrics.length }))
  }
  expect(await page.locator('[data-a2ui-preview]').count()).toBe(0)
  expect(await surface.count()).toBe(1)
  const customer = surface.getByRole('textbox', { name: 'Name', exact: true })
  const quantity = surface.getByRole('spinbutton')
  const settledRequests = requests
  expect(settledRequests).toBeGreaterThan(0)
  expect(await customer.inputValue()).toBe('Ada')
  await customer.fill('Grace')
  await surface.getByText('24', { exact: true }).waitFor()
  await quantity.fill('5')
  await surface.getByText('60', { exact: true }).waitFor()
  await surface.getByText('Bulk order').waitFor()
  await quantity.fill('11')
  await surface.getByText('120', { exact: true }).waitFor()
  expect(await quantity.inputValue()).toBe('10')
  await surface.getByRole('button', { name: 'Reset quantity' }).click()
  await surface.getByText('24', { exact: true }).waitFor()
  expect(await quantity.inputValue()).toBe('2')
  expect(await surface.getByText('Bulk order').count()).toBe(0)
  const add = surface.getByRole('button', { name: 'Add row' })
  const submit = surface.getByRole('button', { name: 'Submit order' })
  const rows = surface.getByRole('textbox', { name: 'Item' })
  await add.click()
  await surface.getByText('Item required').waitFor()
  expect(await submit.isDisabled()).toBe(true)
  await rows.first().fill('Tea')
  await add.click()
  expect(await add.isDisabled()).toBe(true)
  await rows.last().fill('Coffee')
  expect(await submit.isEnabled()).toBe(true)
  await surface.getByRole('button', { name: 'Remove row 1' }).click()
  expect(await rows.inputValue()).toBe('Coffee')
  await rows.fill('Water')
  await add.click()
  expect(await rows.first().inputValue()).toBe('Water')
  expect(await rows.last().inputValue()).toBe('')
  expect(await customer.inputValue()).toBe('Grace')
  expect(requests).toBe(settledRequests)
}, 120_000)
