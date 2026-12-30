/** Identity, direction and composition rules for source contributions. */

import { describe, expect, it } from 'vitest'
import ts from 'typescript'
import { contributionGraph, type Contribution, type ContributionLink } from './contribution-model.ts'
import { protocolImports, sourceDefinitions } from './contribution-source.ts'
import { describeContribution } from './contribution-facets.ts'

const first: Contribution = {
  owner: 'shell', kind: 'tool', key: 'bash', packageVersion: '1', description: 'Run a command', source: 'src/index.ts',
}
const second: Contribution = { ...first, owner: 'persistent-shell' }
const outer: Contribution = { ...first, kind: 'composite', key: 'outer' }
const inner: Contribution = { ...outer, key: 'inner' }
const nested: ContributionLink = { from: 'shell:composite:outer', relation: 'contains', to: 'shell:composite:inner' }
const member: ContributionLink = { from: 'shell:composite:inner', relation: 'contains', to: 'shell:tool:bash' }

describe('contribution graph', () => {
  it('separates explicit types from named values and keeps original import names', () => {
    const imports = protocolImports('demo', ts.createSourceFile('demo.ts', `
      import type { Session } from '@deepseek-ai/dsh-session'
      import { createMessage as create, type MessageSource } from '@deepseek-ai/dsh-llm/message'
      import { createMessage as other } from '@deepseek-ai/dsh-llm/message'
      import { SessionId } from '@deepseek-ai/dsh-session'
      import type {} from '@deepseek-ai/dsh-session'
      import { unrelated } from '@deepseek-ai/dsh-llm-mock'
    `, ts.ScriptTarget.Latest), new Map([
      ['@deepseek-ai/dsh-session', 'session:package:root'],
      ['@deepseek-ai/dsh-llm/message', 'llm:protocol:message'],
    ]))
    expect(imports.map(edge => [edge.relation, edge.usage?.names])).toEqual([
      ['imports', ['createMessage']], ['references', ['Session']], ['references', ['MessageSource']],
    ])
    const nodes: Contribution[] = [
      { ...first, owner: 'demo', kind: 'package', key: 'root' },
      { ...first, owner: 'session', kind: 'package', key: 'root' },
      { ...first, owner: 'llm', kind: 'protocol', key: 'message' },
    ]
    expect(contributionGraph(nodes, imports).paths).toEqual([])
    const { from, relation, to } = imports[0]!
    expect(() => contributionGraph(nodes, [{ from, relation, to }])).toThrow('Invalid import evidence')
    expect(() => contributionGraph(nodes, [{ ...imports[0]!, binding: 'adapter' }])).toThrow('Invalid adapter binding')
    expect(() => contributionGraph(nodes, [{ ...imports[0]!, relation: 'requires' }])).toThrow('Invalid relation')
  })

  it('keeps two roles for one definition and isolates requirements to their operation paths', () => {
    const service: Contribution = { ...first, kind: 'service', key: 'runtime' }
    const read: ContributionLink = { ...member, member: { role: 'reader', mode: 'required', operation: 'read', result: 'text' } }
    const edit: ContributionLink = { ...member, member: { role: 'editor', mode: 'optional', operation: 'edit', result: 'file' } }
    const requirement: ContributionLink = {
      from: member.to, relation: 'requires', to: 'shell:service:runtime', phase: 'call', feature: 'local',
    }
    const other: ContributionLink = { ...nested, to: 'persistent-shell:tool:bash' }
    const { paths } = contributionGraph([service, outer, inner, first, second], [edit, nested, requirement, other, read])
    const branches = paths.filter(path => path.origin === nested.from && path.target === member.to)
    expect(branches.map(path => path.steps[1]?.member?.role)).toEqual(['editor', 'reader'])
    expect(branches.map(path => path.requirements)).toEqual([[requirement], [requirement]])
    expect(paths.find(path => path.target === other.to)?.requirements).toEqual([])
    const scoped = { ...requirement, from: member.from, forOperation: 'edit' }
    const definitions = [service, outer, inner, first]
    const scopedPaths = contributionGraph(definitions, [scoped, edit, nested, read]).paths
    expect(scopedPaths.filter(path => path.requirements.length).map(path => path.steps.at(-1)?.member?.operation))
      .toEqual(['edit', 'edit'])
    expect(() => contributionGraph(definitions, [scoped, nested, read])).toThrow('Invalid operation requirement')
    expect(() => contributionGraph(definitions, [{ ...scoped, phase: 'mount' }, nested, edit])).toThrow('Invalid operation requirement')
    expect(() => contributionGraph(definitions, [{ ...nested, member: { role: 'child', mode: 'required', registeredName: true } }, edit]))
      .toThrow('Expected a named tool')
  })

  it('permits alternatives with one public result and rejects ambiguous roles and incomplete checks', () => {
    const definitions = [inner, first, second]
    const slot = { role: 'backend', mode: 'select', operation: 'run', result: 'text' } as const
    const a = { ...member, member: slot }
    const b: ContributionLink = { ...a, to: 'persistent-shell:tool:bash' }
    expect(contributionGraph(definitions, [a, b]).paths).toHaveLength(2)
    expect(() => contributionGraph(definitions, [a, { ...b, member: { ...slot, mode: 'optional' } }])).toThrow('Conflicting role')
    expect(() => contributionGraph(definitions, [a, { ...b, member: { ...slot, role: 'alias' } }])).toThrow('Ambiguous operation')
    expect(() => contributionGraph(definitions, [{ ...a, member: { ...slot, result: '' } }])).toThrow('Incomplete operation')
    expect(() => contributionGraph(definitions, [{ ...a, member: { ...slot, mode: 'conditional' } }])).toThrow('Invalid composition')
    expect(() => contributionGraph(definitions, [{ ...a, feature: 'local' }])).toThrow('Invalid feature')
  })

  it('keeps render resources separate from temporary file conversion', () => {
    const office = { ...first, owner: 'tool-document' }
    const render = describeContribution({ ...office, key: 'document_render' }, 'document')
    const convert = describeContribution({ ...office, key: 'document_convert' }, 'document')
    expect(render.resources).toContain('model.imageInput')
    expect(convert.resources).not.toContain('model.imageInput')
    expect(convert.roles).toContain('convert')
    expect(convert.flow).toEqual(['input', 'output', 'feedback'])
  })

  it('qualifies equal names and retains identity across source and version changes', () => {
    const { definitions } = contributionGraph([first, second, { ...first, kind: 'command' }], [])
    expect(definitions.map(item => item.id)).toEqual(['persistent-shell:tool:bash', 'shell:command:bash', 'shell:tool:bash'])
    const revised = { ...first, source: 'other.ts', packageVersion: '2' }
    expect(contributionGraph([revised], []).definitions[0]?.id).toBe('shell:tool:bash')
  })

  it('resolves forward references and sorts independently of discovery order', () => {
    const graph = contributionGraph([outer, first, inner], [nested, member])
    expect(graph).toEqual(contributionGraph([inner, first, outer], [member, nested]))
  })

  it('rejects duplicate identities, incomplete metadata and conflicting owners', () => {
    expect(() => contributionGraph([first, { ...first, packageVersion: '2' }], [])).toThrow('Duplicate contribution')
    expect(() => contributionGraph([{ ...first, owner: 'one:two' }], [])).toThrow('Incomplete contribution')
    const owner: Contribution = { ...second, kind: 'package', key: 'root' }
    expect(() => contributionGraph([first, owner], [
      { from: 'persistent-shell:package:root', relation: 'owns', to: 'shell:tool:bash' },
    ])).toThrow('Wrong owner')
  })

  it('reports dangling, mistyped and duplicate links', () => {
    expect(() => contributionGraph([inner], [member])).toThrow('Missing contribution: shell:tool:bash')
    expect(() => contributionGraph([first, inner], [{ ...member, relation: 'provides' }])).toThrow('Invalid relation')
    expect(() => contributionGraph([first, inner], [{ ...member, member: {
      role: 'reader', mode: 'optional', arguments: { action: 'read' },
    } }])).toThrow('Invalid operation arguments')
    expect(() => contributionGraph([first, inner], [member, member])).toThrow('Duplicate relation')
  })

  it('rejects empty and recursive compositions and reports the cycle', () => {
    expect(() => contributionGraph([outer], [])).toThrow('Empty composition')
    expect(() => contributionGraph([outer, inner], [
      nested, { ...nested, from: nested.to, to: nested.from },
    ])).toThrow('shell:composite:outer -> shell:composite:inner -> shell:composite:outer')
  })
})

describe('source definitions', () => {
  it('identifies named inline projections and commands without counting lookalikes', () => {
    const source = `
      const stateSchema = schema
      const projection = { key: 'goal', stateVersion: 1, init() {}, apply() {}, stateSchema }
      const unrelated = { key: 'noise', stateVersion: 2 }
      commandCtx.commands.register({ name: 'goal' })
      ctx.tools.register({ name: 'other' })
      ctx.commands.register({ name: runtimeName })
      // ctx.commands.register({ name: 'example' })
    `
    expect(sourceDefinitions(ts.createSourceFile('example.ts', source, ts.ScriptTarget.Latest)).map(item => [item.kind, item.key])).toEqual([
      ['projection', 'goal'], ['command', 'goal'],
    ])
    expect(sourceDefinitions(ts.createSourceFile('empty.ts', 'export {}', ts.ScriptTarget.Latest))).toEqual([])
  })
})
