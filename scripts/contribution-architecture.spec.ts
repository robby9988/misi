/** Regression examples for protocol direction and catalog/source alignment. */
import { describe, expect, it } from 'vitest'
import ts from 'typescript'
import { checkProtocol, checkRootImports, modelSites, packageArchitecture, packageCycles } from './contribution-architecture.ts'

function source(text: string, file = 'plugin.ts') {
  return ts.createSourceFile(file, text, ts.ScriptTarget.Latest)
}

describe('workspace dependency directions', () => {
  const owners = new Set(['demo', 'tools', 'llm', 'session'])
  const inspect = (text: string, file = 'src/input/index.ts') =>
    packageArchitecture('demo', 'packages/core/demo', [source(text, 'packages/core/demo/' + file)], owners)

  it('records value imports including lazy imports and re-exports, excluding type imports and self references', () => {
    const row = inspect(`
      import type { Session } from '@deepseek-ai/dsh-session'
      export * from '@deepseek-ai/dsh-tools/pipeline'
      import('@deepseek-ai/dsh-llm/message')
      import '@deepseek-ai/dsh-demo'
      import '../types.ts'
    `)
    expect(row.dependencies).toEqual(['llm', 'tools'])
    expect(row.errors).toEqual([])
    expect(row.input).toEqual(['packages/core/demo/src/input/index.ts'])
  })

  it('routes both directions through shared modules, including type-only and nested imports', () => {
    expect(inspect("import type { Repeat } from '../output/repeats.ts'").errors).toHaveLength(1)
    expect(inspect("export * from '../../input/items.ts'", 'src/output/tools/index.ts').errors).toHaveLength(1)
    expect(inspect("import('../output/run.ts')").errors).toHaveLength(1)
    expect(inspect("import './input/items.ts'; import './output/run.ts'", 'src/index.ts').errors).toEqual([])
  })

  it('distinguishes a shared provider from a circular import chain', () => {
    const graph = new Map([['a', ['b', 'c']], ['b', ['c']], ['c', []]])
    expect(packageCycles(graph)).toEqual([])
    graph.set('c', ['a'])
    expect(packageCycles(graph)).toEqual(['Package import cycle: a → b → c → a'])
  })
})

describe('protocol entry consumers', () => {
  it('allows type references, leaf imports and packages with genuine runtime imports', () => {
    const helper = source("import { createUserMessage as message } from '@deepseek-ai/dsh-llm'")
    expect(checkRootImports('example', [helper])).toEqual([expect.stringContaining('plugin.ts')])
    expect(checkRootImports('example', [helper, source("import LlmRuntime from '@deepseek-ai/dsh-llm'")])).toEqual([])
    expect(checkRootImports('example', [source(`
      import type { Session } from '@deepseek-ai/dsh-session'
      import { SessionSeq } from '@deepseek-ai/dsh-session/types'
      export type { LlmRuntime } from '@deepseek-ai/dsh-llm'
    `)])).toEqual([])
    expect(checkRootImports('example', [source("export { SessionId as id, type Session } from '@deepseek-ai/dsh-session'")]))
      .toEqual([expect.stringContaining('session/types')])
  })

  it.each([
    "import '@deepseek-ai/dsh-llm'",
    "export * from '@deepseek-ai/dsh-llm'",
    "import * as runtime from '@deepseek-ai/dsh-llm'",
    "const runtime = import('@deepseek-ai/dsh-llm')",
  ])('keeps Agent and Session independent of runtime roots through %s', (text) => {
    for (const owner of ['agent', 'session']) expect(checkRootImports(owner, [source(text)])).toHaveLength(1)
  })

  it('follows local helper exports and reports the route to a business dependency', () => {
    const entry = 'src/message.ts'
    const check = (helper: string) => checkProtocol(entry, file => file === entry
      ? "export { message } from './helper.ts'" : helper)
    expect(check("import type { Agent } from '@deepseek-ai/dsh-agent'")).toEqual([])
    expect(check("import { brandString } from '@deepseek-ai/dsh-brand'")).toEqual([])
    expect(check("export * from './message.ts'")).toEqual([])
    for (const text of [
      "export * from './index.ts'", "import '../other.ts'", "import('@deepseek-ai/dsh-agent')",
      "import { tool } from '@deepseek-ai/dsh-tool-memory'",
    ]) expect(check(text)).toEqual([expect.stringContaining('src/message.ts → src/helper.ts')])
  })
})

describe('model source evidence', () => {
  it('distinguishes direct inference from comments, type references and unrelated streams', () => {
    const inspect = (text: string) => modelSites('demo', source(text))
    expect(inspect('ctx.llm.prepareCall(config)').invokes).toBe(true)
    expect(inspect('llm?.stream(input)').invokes).toBe(true)
    expect(inspect('type Call = typeof ctx.llm.stream; other.stream(); // ctx.llm.stream()').invokes).toBe(false)
    expect(inspect("ctx.llm.registerAdapter(routes, adapter, 'demo:provider:llm')").providers)
      .toEqual(new Set(['demo:provider:llm']))
    expect(() => inspect('ctx.llm.registerAdapter(routes, adapter)')).toThrow('adapter identity')
    expect(() => inspect("ctx.llm.registerAdapter(routes, adapter, 'other:provider:llm')")).toThrow('adapter identity')
  })
})
