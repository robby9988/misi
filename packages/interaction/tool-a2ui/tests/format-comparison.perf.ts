/** Offline wire-size diagnostic. External dependencies live in a caller-supplied scratch directory. */
import assert from 'node:assert/strict'
import { spawnSync } from 'node:child_process'
import { createRequire } from 'node:module'
import { resolve } from 'node:path'
import { compileA2UISurface, type A2UITreeComponentInput } from '@deepseek-ai/dsh-util-a2ui-protocol'
import { calculations, samples } from './quality-cases.ts'

const directory = process.argv[2]
if (!directory) throw new Error('Supply the directory containing tokenizer.json and the OpenUI installation.')
const load = createRequire(resolve(directory, 'package.json'))
interface Element {
  typeName: string
  props: Record<string, unknown>
  partial: boolean
}
interface ParseResult {
  root: Element | null
  meta: { incomplete: boolean; errors: unknown[]; unresolved: unknown[] }
}
const openui: unknown = load('@openuidev/lang-core')
assert(openui && typeof openui === 'object' && 'createParser' in openui && typeof openui.createParser === 'function')
const createParser = openui.createParser as (schema: object) => { parse(source: string): ParseResult }

// One fixed positional vocabulary for the entire corpus, including optional gaps.
const positions: Record<string, string[]> = {
  Column: ['children'], Card: ['title', 'children'], Text: ['text'], Badge: ['label'],
  Progress: ['value', 'max'], Metric: ['value', 'label'], Table: ['columns', 'rows', 'searchable', 'rowsPath'],
  Chart: ['data', 'chartType'], NumberField: ['bind', 'min', 'max'], Slider: ['bind', 'min', 'max'],
  TextField: ['bind', 'label'], CheckBox: ['bind', 'label'], Switch: ['bind', 'label'],
  Button: ['label', 'action'], List: ['itemsPath', 'newItem', 'removable', 'children'],
}
const properties = (names: string[]) => Object.fromEntries(names.map(name => [name, {}]))
const parser = createParser({
  properties: properties(Object.keys(positions)),
  $defs: Object.fromEntries(Object.entries(positions).map(([type, keys]) =>
    [type, { type: 'object', properties: properties(keys) }])),
})

function encode(node: A2UITreeComponentInput): string {
  const keys = positions[node.type]
  assert(keys)
  const args = keys.map((key) => {
    if (key === 'children' && node.children) return '[' + node.children.map(encode).join(',') + ']'
    return JSON.stringify(key === 'action' ? node.action : node.props?.[key])
  })
  while (args.length && args.at(-1) === undefined) args.pop()
  return node.type + '(' + args.map(arg => arg ?? 'null').join(',') + ')'
}

function decode(node: Element): A2UITreeComponentInput {
  assert(!node.partial && Object.hasOwn(positions, node.typeName))
  const { children, action, ...fields } = node.props
  const props = Object.fromEntries(Object.entries(fields).filter(([, value]) => value !== null))
  return {
    type: node.typeName,
    ...(Object.keys(props).length ? { props } : {}),
    ...(children ? { children: (children as Element[]).map(decode) } : {}),
    ...(action ? { action: action as NonNullable<A2UITreeComponentInput['action']> } : {}),
  }
}

const corpus = samples.filter(sample => !sample.update).map(({ tree, dataModel }) => ({ tree, dataModel }))
for (const [, call, operand] of calculations) {
  corpus.push({ tree: { type: 'Column', children: [
    { type: 'NumberField', props: { bind: '/quantity' } },
    { type: 'Metric', props: { value: { call, args: [{ path: '/quantity' }, operand] } } },
  ] }, dataModel: { quantity: 4 } })
}
corpus.push({ tree: { type: 'List', props: { itemsPath: '/items', newItem: { name: '' }, removable: true },
  children: [{ type: 'TextField', props: { bind: './name', label: '名称' } }] }, dataModel: { items: [] } })
for (const size of [8, 32, 128]) {
  const children = Array.from({ length: size }, (_, index) => ({
    type: 'Metric', props: { label: '区域 ' + String(index), value: index * 17 },
  }))
  corpus.push({ tree: { type: 'Column', children }, dataModel: undefined })
}

const inputs = corpus.map(({ tree, dataModel }) => {
  const shared = { surfaceId: 'panel', title: 'Report', ...(dataModel && { dataModel }) }
  const source = 'root = ' + encode(tree)
  const parsed = parser.parse(source)
  assert(parsed.root && !parsed.meta.incomplete && !parsed.meta.errors.length && !parsed.meta.unresolved.length, source)
  const restored = decode(parsed.root)
  assert.deepEqual(restored, tree)
  const compiled = compileA2UISurface({ ...shared, placement: 'inline', tree: restored })
  assert(compiled.ok)
  return [
    JSON.stringify({ ...shared, placement: 'inline', catalogId: 'dsh.a2ui.v1', tree }),
    JSON.stringify({ ...shared, tree }),
    JSON.stringify({ ...shared, source }),
  ]
})
const count = spawnSync('python', ['-c', [
  'import json, sys',
  'from tokenizers import Tokenizer',
  'tokenizer = Tokenizer.from_file(sys.argv[1])',
  'rows = json.loads(sys.stdin.buffer.read())',
  'print(json.dumps([[len(tokenizer.encode(text, add_special_tokens=False).ids) for text in row] for row in rows]))',
].join('\n'), resolve(directory, 'tokenizer.json')], { input: JSON.stringify(inputs), encoding: 'utf8' })
if (count.status !== 0) throw new Error(count.stderr || String(count.error))
const tokens: unknown = JSON.parse(count.stdout)
assert(Array.isArray(tokens) && tokens.length === inputs.length)
assert(tokens.every((row: unknown): row is [number, number, number] =>
  Array.isArray(row) && row.length === 3 && row.every((n: unknown) => typeof n === 'number' && Number.isSafeInteger(n) && n > 0)))
const savings = tokens.map(([, compact, lang]) => (compact - lang) / compact).sort((a, b) => a - b)
const totals = [0, 1, 2].map(index => tokens.reduce((sum, row) => sum + Number(row[index]), 0))
console.log(JSON.stringify({
  cases: corpus.length, formats: ['explicit JSON', 'minimal JSON', 'OpenUI in JSON'], totals,
  medianSavingAgainstMinimal: savings[Math.floor(savings.length / 2)],
  smallerThanMinimal: savings.filter(value => value > 0).length, tokens,
}))
