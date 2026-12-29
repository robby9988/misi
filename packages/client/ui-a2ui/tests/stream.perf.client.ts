/** Offline CPU diagnostic for a long tool argument with fixed fragment boundaries. */
import assert from 'node:assert/strict'
import { performance } from 'node:perf_hooks'
import { PartialArguments } from '@deepseek-ai/dsh-util-values'
import { DEFAULT_MAX_SURFACE_BYTES } from '@deepseek-ai/dsh-util-a2ui-protocol'
import { compilePreviewSurface } from '../src/client/fence.ts'

const children = Array.from({ length: 160 }, (_, index) => ({
  type: 'Metric', props: { label: 'Region ' + String(index), value: index * 17 },
}))
const tree = { type: 'Column', children }
const fields = { surfaceId: 'panel', title: 'Report', placement: 'inline' as const }
const input = JSON.stringify({ ...fields, tree })
const expected = compilePreviewSurface({ ...fields, tree }, () => 'Report', 'panel')
assert(expected)

function run(mode: string) {
  const args = new PartialArguments()
  const read = () => mode === 'complete' ? args.value('tree') : args.recordPrefix('tree', DEFAULT_MAX_SURFACE_BYTES, mode === 'batched')
  read()
  let publications = 0
  let firstChunk = 0
  let fragments = 0
  let final: ReturnType<typeof compilePreviewSurface> | undefined
  let parseMs = 0
  for (let offset = 0; offset < input.length; offset += 24) {
    fragments++
    const start = performance.now()
    args.append(input.slice(offset, offset + 24))
    const changed = args.refresh()
    const value = changed ? read() : undefined
    parseMs += performance.now() - start
    if (!value) continue
    const result = compilePreviewSurface({ ...fields, tree: value }, () => 'Report', 'panel')
    assert(result)
    firstChunk ||= fragments
    publications++
    final = result
  }
  assert.deepEqual(final, expected)
  return { parseMs, firstChunk, fragments, publications }
}

for (const mode of ['complete', 'every', 'batched']) {
  for (let i = 0; i < 5; i++) run(mode)
  const samples = Array.from({ length: 21 }, () => {
    const start = performance.now()
    const result = run(mode)
    return { ...result, totalMs: performance.now() - start }
  })
  const median = (key: 'parseMs' | 'totalMs') => samples.map(sample => sample[key]).sort((a, b) => a - b)[10]
  console.log(JSON.stringify({ mode, ...samples[0], parseMs: median('parseMs'), totalMs: median('totalMs') }))
}
