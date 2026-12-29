/** Regression examples for protocol direction and catalog/source alignment. */
import { describe, expect, it } from 'vitest'
import ts from 'typescript'
import { checkProtocol, checkRootImports, modelSites } from './contribution-architecture.ts'

function source(text: string, file = 'plugin.ts') {
  return ts.createSourceFile(file, text, ts.ScriptTarget.Latest)
}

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
