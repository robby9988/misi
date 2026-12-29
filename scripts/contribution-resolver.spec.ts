/** Composition decisions across independent operations, providers and model steps. */
import { describe, expect, it } from 'vitest'
import { assertToolOrigins } from './gen-tool-catalog.ts'
import { contributionGraph, type Contribution, type ContributionLink } from './contribution-model.ts'
import { parseEvidence, renderResolution, resolveComposition } from './contribution-resolver.ts'

function definition(kind: Contribution['kind'], key: string): Contribution {
  return { owner: 'demo', kind, key, source: 'demo.ts', packageVersion: '1', description: key }
}

const root = 'demo:composite:office'
const convert = 'demo:tool:convert'
const render = 'demo:tool:render'
const provider = 'demo:service:llm'
const entries = [
  definition('composite', 'office'), definition('tool', 'convert'), definition('tool', 'render'),
  definition('service', 'llm'), definition('skill', 'guide'),
]
const links: ContributionLink[] = [
  { from: root, relation: 'contains', to: convert, member: { role: 'writer', operation: 'convert', result: 'file', mode: 'required' } },
  { from: root, relation: 'contains', to: render, gate: 'active', condition: 'Agent activated',
    member: { role: 'viewer', operation: 'preview', result: 'images', mode: 'conditional' } },
  { from: root, relation: 'contains', to: 'demo:skill:guide', member: { role: 'guide', mode: 'optional' } },
  { from: render, relation: 'requires', to: provider, phase: 'call', feature: 'imageInput' },
]
const graph = contributionGraph(entries, links)

describe('contribution resolution', () => {
  it('keeps absent evidence unknown and isolates preferences from required operations', () => {
    const facts = { [convert]: true, [provider]: true, active: true, [render]: true }
    expect(resolveComposition(graph, root, { evidence: { facts } }).status).toBe('unknown')
    const evidence = { facts: { ...facts, [provider + '.imageInput']: false } }
    const report = resolveComposition(graph, 'office', { required: ['convert'], preferred: ['preview'], evidence })
    expect(report.status).toBe('ready')
    expect(report.preferred.map(item => item.status)).toEqual(['unknown', 'blocked'])
    expect(renderResolution(report)).toContain('[blocked] demo:service:llm.imageInput · call')
    expect(resolveComposition(graph, root, { required: ['convert', 'preview'], evidence }).status).toBe('blocked')
    expect(renderResolution(resolveComposition(graph, root, { required: ['convert'], evidence }))).not.toContain(provider)
  })

  it('short-circuits disabled branches and checks the service independently of its feature', () => {
    const report = resolveComposition(graph, root, { evidence: { facts: { active: false } } })
    expect(report.status).toBe('blocked')
    expect(renderResolution(report)).not.toContain('imageInput')
    const facts = { [render]: true, active: true, [provider + '.imageInput']: true }
    expect(resolveComposition(graph, root, { required: ['preview'], evidence: { facts } }).status).toBe('unknown')
  })

  it('keeps candidate checks within nested roles and selects any suitable provider', () => {
    const wrapper = 'demo:composite:wrapper'
    const nested = contributionGraph([...entries, definition('composite', 'wrapper')], [
      { from: wrapper, relation: 'contains', to: root, member: { mode: 'required', role: 'office' } },
      ...([convert, render] as const).map((id): ContributionLink => ({
        from: root, relation: 'contains', to: id,
        member: { role: 'backend', mode: 'select', operation: 'generate', result: 'stream' },
      })),
    ])
    const resolve = (facts: Record<string, boolean>) => resolveComposition(nested, wrapper, { evidence: { facts } })
    expect(resolve({ [convert]: false }).status).toBe('unknown')
    expect(resolve({ [convert]: false, [render]: false }).status).toBe('blocked')
    expect(resolve({ [convert]: false, [render]: true }).status).toBe('ready')
    expect(renderResolution(resolve({}))).toContain('generate → stream (any)')
    const restricted = contributionGraph(nested.definitions, [...nested.relations,
      { from: root, relation: 'requires', to: provider, phase: 'call', forOperation: 'generate' },
    ])
    expect(resolveComposition(restricted, wrapper, {
      evidence: { facts: { [convert]: true, [provider]: false } },
    }).status).toBe('blocked')
  })

  it('requires the configured exposure, underlying tool and selected backend together', () => {
    const exposure = 'demo:exposure:fork'
    const backend = 'demo:provider:fork'
    const delegation = contributionGraph([...entries, definition('exposure', 'fork'), definition('provider', 'fork')], [
      { from: root, relation: 'contains', to: exposure, member: { role: 'fork', mode: 'required' } },
      { from: exposure, relation: 'selects', to: backend },
      { from: exposure, relation: 'exposes', to: convert },
    ])
    const evidence = { facts: { [exposure]: true, [convert]: true, [backend]: false } }
    expect(resolveComposition(delegation, root, { evidence }).status).toBe('blocked')
  })

  it('respects visibility and disposal even when the captured object matches', () => {
    const row = {
      name: 'convert', definitionId: convert, visibility: 'visible', via: ['leaf'],
      registration: { instanceId: 12, state: 'active' }, programs: [],
    }
    const resolve = (...toolPaths: object[]) => resolveComposition(graph, root, {
      required: ['convert'], evidence: parseEvidence(JSON.stringify({ toolPaths })),
    })
    expect(resolve(row).status).toBe('unknown')
    const stale = { ...row, declared: true, registration: { instanceId: 10, state: 'disposed' } }
    expect(resolve(stale).status).toBe('blocked')
    expect(resolve({ ...row, visibility: 'shadowed', declared: true }).status).toBe('blocked')
    expect(resolve({ ...row, declared: false }).status).toBe('blocked')
    expect(resolve(stale, { ...row, declared: false, programs: ['run_code'] }).status).toBe('ready')
    expect(resolve({ ...row, declared: true }).status).toBe('ready')
    const evidence = parseEvidence(JSON.stringify({ facts: { [convert]: true }, toolPaths: [row] }))
    expect(() => resolveComposition(graph, root, { evidence })).toThrow('Conflicting tool evidence')
  })

  it('separates pending SDK capture, later installations and snapshots from different viewers', () => {
    const observation = { observationId: 'first', viewerId: 1, stepId: 10 }
    const row = {
      name: 'convert', definitionId: convert, visibility: 'visible', via: [], observation,
      registration: { registryId: 1, instanceId: 9, state: 'active' }, programs: [], declared: false,
    }
    const resolve = (...toolPaths: object[]) => resolveComposition(graph, root, {
      required: ['convert'], evidence: parseEvidence(JSON.stringify({ toolPaths })),
    }).status
    expect(resolve({ ...row, pendingProgram: true })).toBe('unknown')
    expect(resolve({ ...row, programs: ['run_code'] })).toBe('ready')
    expect(resolve(row)).toBe('blocked')
    expect(resolve({ ...row, declared: true, name: 'different' })).toBe('blocked')
    expect(resolve({ ...row, declared: true, registration: { ...row.registration, instanceId: 11 } })).toBe('blocked')
    for (const change of [{ viewerId: 2 }, { stepId: 11 }, { observationId: 'second' }]) {
      expect(() => resolve(row, { ...row, observation: { ...observation, ...change } })).toThrow('Mixed tool observations')
    }
    expect(() => resolve(row, { ...row, registration: { ...row.registration, registryId: 2 } })).toThrow('Mixed')
  })

  it('matches both the configured entry and its provider on one path', () => {
    const exposure = 'demo:exposure:fork'
    const exposed = contributionGraph([...entries, definition('exposure', 'fork')], [
      { from: root, relation: 'contains', to: exposure, member: { role: 'fork', mode: 'required' } },
      { from: exposure, relation: 'exposes', to: convert, publicName: 'fork', providerName: 'clone' },
    ])
    const resolve = (name: string, providerName?: string) => resolveComposition(exposed, root, {
      evidence: parseEvidence(JSON.stringify({ facts: { [exposure]: true }, toolPaths: [{
        name, providerName, definitionId: convert, via: [], visibility: 'visible', programs: [], declared: true,
        registration: { instanceId: 1, state: 'active' },
      }] })),
    }).status
    expect(resolve('fork', 'clone')).toBe('ready')
    expect(resolve('convert', 'clone')).toBe('blocked')
    expect(resolve('fork', 'spawn')).toBe('blocked')
    expect(resolve('fork')).toBe('unknown')
    expect(() => contributionGraph(entries, [{ ...links[0]!, publicName: 'fork' }])).toThrow('Invalid exposure')
  })

  it('requires a visible owner match during schema harvest', () => {
    const verify = (definitionId?: string, visibility = 'visible') => {
      assertToolOrigins('@deepseek-ai/dsh-demo', ['convert'], [{ name: 'convert', visibility, definitionId }])
    }
    expect(() => { verify(convert) }).not.toThrow()
    expect(() => { verify() }).toThrow('Missing visible')
    expect(() => { verify('another:tool:convert') }).toThrow('Missing visible')
    expect(() => { verify(convert, 'shadowed') }).toThrow('Missing visible')
  })

  it('rejects invalid snapshots, unresolved names and inconsistent operation requests', () => {
    expect(() => parseEvidence('{"facts":{"active":"true"}}')).toThrow()
    expect(() => parseEvidence('{"toolPaths":[{}]}')).toThrow()
    expect(() => resolveComposition(graph, 'missing')).toThrow('Expected one composite')
    expect(() => resolveComposition(graph, root, { required: ['typo'] })).toThrow('Unknown operation')
    expect(() => resolveComposition(graph, root, { preferred: ['preview'] })).toThrow('require at least one')
    expect(() => resolveComposition(graph, root, { required: ['preview'], preferred: ['preview'] })).toThrow('both required')
    expect(() => resolveComposition(graph, root, { evidence: { facts: { typo: true } } })).toThrow('Unknown contribution fact')
    expect(() => contributionGraph(entries, [{ ...links[0]!, gate: 'invalid' }])).toThrow('Invalid condition key')
    const missing = contributionGraph(entries, [{ ...links[0]!, condition: 'Unavailable observation' }])
    expect(() => resolveComposition(missing, root)).toThrow('Missing observation key')
  })
})
