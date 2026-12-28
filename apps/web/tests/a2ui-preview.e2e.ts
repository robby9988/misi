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
  const last = ',{"type":"TextField","props":{"label":"Name","bind":"/name"}}]},"dataModel":{"name":"Ada"}}'
  const replay: ReplayOverrideDoc = [
    { kind: 'chunks', chunks: [
      { type: 'block-start', index: 0, blockType: 'tool-call' },
      { type: 'tool-call-delta', index: 0, id, name, argumentsDelta: first },
      { type: 'tool-call-delta', index: 0, id, argumentsDelta: last },
      { type: 'block-end', index: 0, block: { type: 'tool-call', id, name, arguments: first + last } },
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
  })
  onTestFinished(() => scaffold.close())
  const browser = await chromium.launch()
  onTestFinished(() => browser.close())
  const page = await newEnglishPage(browser, 900)
  await page.goto(scaffold.authenticatedUrl, { waitUntil: 'load' })
  await page.waitForSelector('[class*="frame"]')
  await connectFreshWorkspace(page, scaffold.workspaceCwd, 'a2ui-preview')
  const gate = Promise.withResolvers<undefined>()
  const dispose = scaffold.ctx.on('llm/stream', async function* (_options, next) {
    for await (const chunk of next()) {
      yield chunk
      if (chunk.type === 'tool-call-delta' && chunk.argumentsDelta === first) await gate.promise
    }
  }, { prepend: true })
  const settled = scaffold.whenTurnSettled(60_000)
  try {
    const input = page.locator('[data-composer-input]').first()
    await input.fill('Show the order form')
    await input.press('Enter')
    const preview = page.locator('[data-a2ui-preview]')
    await preview.waitFor({ state: 'attached', timeout: 15_000 })
    await expandOwningTurnProcess(page, preview)
    await preview.getByText('Order total').waitFor({ timeout: 5000 })
    expect(await preview.getAttribute('inert')).not.toBeNull()
    expect(await page.locator('[data-a2ui-surface]').count()).toBe(0)
  } finally {
    gate.resolve(undefined)
    dispose()
    await settled
  }
  const surface = page.locator('[data-a2ui-surface]')
  await surface.waitFor({ timeout: 10_000 })
  expect(await page.locator('[data-a2ui-preview]').count()).toBe(0)
  expect(await surface.count()).toBe(1)
  expect(await surface.locator('input').inputValue()).toBe('Ada')
  await surface.locator('input').fill('Grace')
  expect(await surface.locator('input').inputValue()).toBe('Grace')
}, 120_000)
