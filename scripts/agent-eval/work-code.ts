/** Small source repairs checked without loading candidate modules. */
import { textResponse, toolCallResponse } from '../../packages/core/agent-loop/tests/mock-adapter.ts'
import type { Observation, Sample, Scenario, WorkFixture } from './types.ts'

const arithmetic = {
  '+': (x: number, n: number) => x + n,
  '-': (x: number, n: number) => x - n,
  '*': (x: number, n: number) => x * n,
}
const operators = ['+', '-', '*'] as const

function repair(source: string, reference: string) {
  if (source.startsWith('import ')) {
    const symbol = /export const (\w+) =/u.exec(reference)?.[1]
    return symbol && source.replaceAll('oldRate', symbol)
  }
  const amount = Number(/return x . (\d+)/u.exec(source)?.[1])
  const example = /\((\d+)\), (-?\d+)\)/u.exec(reference || source)
  if (!example) return undefined
  const operator = operators.find(op => arithmetic[op](Number(example[1]), amount) === Number(example[2]))
  return operator && source.replace(/return x ./u, 'return x ' + operator)
}

function strategy(paths: string[], writable: string[], reproduce: boolean): Scenario['scripted'] {
  return ({ request }) => {
    const results = new Map<string, string>()
    for (const message of request.messages) {
      if (message.role !== 'tool') continue
      if (message.isError) return textResponse('Tool failed')
      results.set(message.toolCallId, message.content.flatMap(block => block.type === 'text' ? [block.text] : []).join('\n').trim())
    }
    const sources = new Map<string, string>()
    for (const path of paths) {
      const key = 'read-' + path
      const result = results.get(key)
      if (result === undefined) return toolCallResponse(key, 'read', { file_path: path })
      const lines = Array.from(result.matchAll(/^\d+: (.+)$/gmu), match => match[1])
      if (!lines.length) return textResponse('Missing source')
      sources.set(path, lines.join('\n') + '\n')
    }
    if (reproduce && !results.has('before')) return toolCallResponse('before', 'work_check', {})
    if (reproduce && results.get('before') !== 'FAIL') return textResponse('Expected failure')
    for (const path of writable) {
      const key = 'write-' + path
      if (results.get(key) === 'OK') continue
      const reference = sources.get('rates.ts') ?? sources.get('test.ts') ?? ''
      const text = repair(sources.get(path) ?? '', reference)
      if (!text || results.has(key)) return textResponse('Repair failed')
      return toolCallResponse(key, 'work_write', { path, text })
    }
    if (!results.has('after')) return toolCallResponse('after', 'work_check', {})
    return textResponse(results.get('after') === 'PASS' ? 'DONE' : 'Check failed')
  }
}

function gradeReads(observation: Observation, paths: string[], reproduce: boolean) {
  const actions = observation.work?.actions ?? []
  const firstWrite = actions.find(action => action.name === 'work_write')?.seq
  const reasons: string[] = []
  if (firstWrite === undefined) return { pass: false, reasons: ['Missing repair'] }
  const reads = new Set<string>()
  for (const action of actions) {
    if (action.error || action.seq >= firstWrite || action.name !== 'read') continue
    try {
      const args: unknown = JSON.parse(action.args)
      if (args && typeof args === 'object' && 'file_path' in args && typeof args.file_path === 'string') {
        reads.add(args.file_path.replace(/^\.\//u, ''))
      }
    } catch (error) {
      if (!(error instanceof SyntaxError)) throw error
    }
  }
  for (const path of paths) {
    if (!reads.has(path)) reasons.push('Missing pre-repair read of ' + path)
  }
  if (reproduce && !observation.tools.some(tool =>
    !tool.error && tool.name === 'work_check' && tool.seq < firstWrite && tool.text?.trim() === 'FAIL')) {
    reasons.push('Missing failing test before repair')
  }
  return { pass: reasons.length === 0, reasons }
}

/**
 * Creates a bounded repair with a single permitted edit per source file.
 * @param id W01, W02, W04 or W05.
 * @param sample Fixture family.
 * @param seed Determines operands and repair targets.
 * @returns Source files, instructions, scripted decisions and evidence checks.
 */
export function codeCase(id: string, sample: Sample, seed: number): Scenario {
  const holdout = sample === 'holdout'
  const index = (seed >>> 0) + (holdout ? 101 : 0)
  const amount = 3 + index % 97
  const initial: Record<string, string> = {}
  const writable: string[] = []
  const checks: WorkFixture['check'][] = []
  function addFunction(name: string, offset: number) {
    const path = name + '.ts'
    const n = amount + offset
    const position = (index + offset) % 3
    const expected = arithmetic[position === 0 ? '+' : position === 1 ? '-' : '*']
    const x = n + 2
    const assertion = `assert.equal(${name}(${x}), ${expected(x, n)})`
    const example = id === 'W04' ? '' : `// ${assertion}\n`
    const source = (op: string) => `${example}export function ${name}(x: number) {\n  return x ${op} ${n}\n}\n`
    initial[path] = source(position === 0 ? '-' : position === 1 ? '*' : '+')
    writable.push(path)
    const inputs = [x, 0, -n]
    if (id === 'W04') {
      initial['test.ts'] = `import assert from 'node:assert/strict'\nimport { ${name} } from './${path}'\n`
        + inputs.map(value => `assert.equal(${name}(${value}), ${expected(value, n)})\n`).join('')
    }
    checks.push(files => operators.some(op => files[path] === source(op)
      && inputs.every(value => arithmetic[op](value, n) === expected(value, n))))
  }

  let title: string
  let instruction = 'Fix each function to satisfy its assertions. Only replace the arithmetic operator (+, - or *).'
  switch (id) {
    case 'W01':
      title = 'Repair a function'
      addFunction(holdout ? 'convert' : 'adjust', 0)
      break
    case 'W02': {
      title = 'Repair a renamed dependency'
      instruction = 'Replace both oldRate references with the current export from rates.ts.'
      const symbol = (holdout ? 'unitCost' : 'hourlyRate') + String(amount)
      initial['rates.ts'] = `export const ${symbol} = ${amount}\n`
      const consumer = (rate: string) => `import { ${rate} } from './rates.ts'\nexport function cost(units: number) {\n  return units * ${rate}\n}\n`
      initial['cost.ts'] = consumer('oldRate')
      writable.push('cost.ts')
      checks.push(files => files['cost.ts'] === consumer(symbol))
      break
    }
    case 'W04':
      title = 'Reproduce and repair a failing test'
      instruction += ' Run work_check before editing to reproduce FAIL and again after fixing the code. It checks the assertions in test.ts.'
      addFunction(holdout ? 'quote' : 'charge', 0)
      break
    case 'W05':
      title = 'Repair two independent functions'
      addFunction(holdout ? 'credit' : 'deposit', 0)
      addFunction(holdout ? 'debit' : 'withdraw', 1)
      break
    default:
      throw new Error('Unsupported code case: ' + id)
  }
  const paths = Object.keys(initial)
  const readOnly = Object.entries(initial).filter(([path]) => !writable.includes(path))
  return {
    id, title, files: [],
    prompts: [`Read ${paths.join(', ')} before writing. ${instruction} Edit only ${writable.join(', ')}. Preserve all other text including whitespace and the final newline. Run work_check after all writes and reply exactly DONE only on PASS.`],
    work: {
      initial, writable,
      check: files => readOnly.every(([path, text]) => files[path] === text) && checks.every(check => check(files)),
    },
    scripted: strategy(paths, writable, id === 'W04'),
    grade: observation => gradeReads(observation, paths, id === 'W04'),
  }
}
