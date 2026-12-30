/** Resolve workspace tasks using the shipped catalog and a single observation batch. */
import { beforeAll, describe, expect, it } from 'vitest'
import { resolve } from 'node:path'
import { readFileSync } from 'node:fs'
import ts from 'typescript'
import { checkCompositions, checkModelCoverage, selectPackages, workspaceArchitecture } from './contribution-architecture.ts'
import { Context } from '@deepseek-ai/cordis'
import LlmRuntime, { LlmAdapter, type StreamChunk } from '@deepseek-ai/dsh-llm'
import { collectContributions } from './contributions.ts'
import { checkParticipants } from './contribution-participation.ts'
import { contributionGraph, dependencyImpact } from './contribution-model.ts'
import { parseEvidence, resolveComposition } from './contribution-resolver.ts'

const observation = { observationId: 'sample', viewerId: 1, stepId: 12 }
const registration = { registryId: 2, instanceId: 3, fiberId: 4, state: 'active' }
const context = { definitionId: 'agent-instructions:context:workspace', surface: 'agent', registration }
const feedback = { definitionId: 'agent-instructions:feedback:file-touch', surface: 'tools', registration: { ...registration, instanceId: 5 } }
const facts = {
  'tools:service:tools': true, 'system-prompt:service:systemPrompt': true,
  'fs:service:fs': true, 'working-directory:service:workingDirectory': true, 'agent:service:agents': true,
}
const toolPaths = [{ name: 'read', definitionId: 'tool-fs:tool:read', observation, registration,
  declared: true, visibility: 'visible', programs: [], via: [] }]

describe('workspace contributions', () => {
  let graph: Awaited<ReturnType<typeof collectContributions>>
  let report: Awaited<ReturnType<typeof workspaceArchitecture>>
  beforeAll(async () => {
    report = await workspaceArchitecture(collectContributions, resolve(import.meta.dirname, '..'))
    graph = report.graph
  }, 30000)

  it('rejects missing ownership, incomplete paths and requirements promoted from one operation', () => {
    const entries = new Map<string, ts.SourceFile>()
    for (const item of graph.definitions) {
      if (item.kind !== 'package' || !['tool-memory', 'tool-document', 'tool-fs', 'tool-subagent', 'tool-workflow',
        'command-goal', 'goal-round-driver', 'tool-goal', 'tool-jobs'].includes(item.owner)) continue
      const file = resolve(import.meta.dirname, '..', item.source, '../src/index.ts')
      entries.set(item.owner, ts.createSourceFile(file, readFileSync(file, 'utf8'), ts.ScriptTarget.Latest))
    }
    const relations = graph.relations.filter(edge => !['provides', 'exposes', 'selects', 'owns'].includes(edge.relation))
    relations.push({ from: 'tool-memory:composite:memory', relation: 'requires', to: 'llm:service:llm', phase: 'mount' })
    relations.push({ from: 'goal-round-driver:driver:goal-round', relation: 'requires', to: 'subagent:service:subagents', phase: 'mount' })
    const errors = checkCompositions({ ...graph, relations }, entries).join('\n')
    for (const message of ['missing service implementation', 'missing exposed tool', 'missing delegation provider',
      'missing package ownership', 'tool-memory:composite:memory: shared requirements',
      'goal-round-driver:driver:goal-round: shared requirements']) expect(errors).toContain(message)
    entries.set('tool-memory', ts.createSourceFile('plugin.ts', 'export const inject = [variable]', ts.ScriptTarget.Latest))
    expect(() => checkCompositions(graph, entries)).toThrow('literal service name')
  })

  it('detects missing source declarations and stale catalog entries in both directions', () => {
    expect(checkModelCoverage(graph, new Set(), new Set())).toContain('Expected model calls and adapter registrations in workspace sources')
    const errors = checkModelCoverage({
      ...graph, paths: [], relations: graph.relations.filter(edge => !edge.binding),
    }, new Set(['new-call.ts']), new Set(['other:provider:llm'])).join('\n')
    for (const message of ['missing model call', 'missing call-time adapter requirement', 'missing adapter registration',
      'missing inference path', 'new-call.ts: missing model-use definition', 'other:provider:llm: missing provider definition']) {
      expect(errors).toContain(message)
    }
  })

  it('keeps external importers in a batch and rejects an unknown member before rendering', () => {
    const rows = selectPackages(report.packages, ['tools', 'tool-recall', 'tools'])
    expect(rows.map(row => row.owner)).toEqual(['tools', 'tool-recall'])
    expect(rows[0]?.consumers).toContain('agent-loop')
    expect(rows[1]?.contributions).toContain('tool-recall:tool:context_read')
    expect(selectPackages(report.packages, [])).toEqual(report.packages)
    expect(() => selectPackages(report.packages, ['tools', 'unknown-package'])).toThrow('Unknown package: unknown-package')
  })

  it('checks the shipped dependency directions and every resolvable contribution', () => {
    expect(report.violations).toEqual([])
    expect(report.packages.find(item => item.owner === 'agent-loop')?.dependencies).toContain('tools')
    expect(report.packages.find(item => item.owner === 'tool-recall')?.configuration)
      .toContain('packages/bundle/desktop-app/presets/adaptive.patch.yml')
    for (const item of graph.definitions) {
      if (item.kind === 'composite' || item.kind === 'model-use') resolveComposition(graph, item.id)
    }
  }, 30000)

  it.each([
    ['jobs', ['list'], 'output', 'jobs:service:jobs.targetVisible'],
    ['jobs', ['list'], 'wait', 'jobs:service:jobs.targetVisible'],
    ['jobs', ['list'], 'kill', 'jobs:service:jobs.targetVisible'],
    ['jobs', ['list', 'kill'], 'wait', 'tool-jobs:tool:job_output'],
    ['jobs', ['list', 'output', 'wait'], 'kill', 'tool-jobs:tool:job_kill'],
    ['goal', ['inspect', 'manage'], 'continue', 'goal:service:goals.active'],
    ['goal', ['inspect', 'manage'], 'continue', 'goal:service:goals.armed'],
    ['goal', ['inspect', 'manage'], 'continue', 'goal:service:goals.roundAvailable'],
    ['goal', ['inspect', 'manage'], 'continue', 'goal.schedulerReady'],
    ['goal', ['inspect', 'manage'], 'continue', 'session:service:sessions'],
    ['goal', ['inspect', 'continue'], 'manage', 'commands:service:commands'],
    ['goal', ['inspect', 'manage', 'continue'], 'read', 'agent:service:agents.currentOpenTurn'],
    ['goal', ['inspect', 'read', 'update'], 'create', 'goal.directHuman'],
    ['goal', ['inspect', 'read', 'create'], 'update', 'goal.updateAuthorized'],
    ['workflow', ['foreground'], 'background', 'jobs:service:jobs'],
    ['workflow', ['foreground'], 'background', 'jobs:service:jobs.controller'],
    ['workflow', ['foreground'], 'background', 'workflow.enableRunInBackground'],
    ['memory', ['read', 'write', 'search', 'delete'], 'extract', 'llm:service:llm'],
    ['memory', ['read', 'write', 'search', 'delete'], 'extract', 'session-query:service:sessionQuery'],
    ['office', ['convert', 'recalculate'], 'preview', 'llm:service:llm'],
    ['office', ['convert', 'recalculate'], 'preview', 'attachment:service:attachments'],
    ['workspace-reading', ['read', 'metadata'], 'image', 'llm:service:llm'],
    ['workspace-reading', ['read', 'metadata'], 'image', 'attachment:service:attachments'],
    ['workspace-reading', ['read', 'image'], 'metadata', 'fs:service:fs.supportsCompanionMetadata'],
  ] as const)('%s keeps %j available when %s loses %s', (query, required, preferred, dependency) => {
    const facts: Record<string, boolean> = {}
    for (const item of graph.definitions) {
      if (!['protocol', 'package', 'composite'].includes(item.kind)) facts[item.id] = true
    }
    for (const edge of graph.relations) {
      if (edge.gate) facts[edge.gate] = true
      if (edge.feature) facts[`${edge.to}.${edge.feature}`] = true
    }
    const run = () => resolveComposition(graph, query, { required, preferred: [preferred], evidence: { facts } })
    const baseline = run()
    expect(baseline.status).toBe('ready')
    expect(baseline.preferred.every(branch => branch.status === 'ready')).toBe(true)
    facts[dependency] = false
    const report = run()
    expect(report.status).toBe('ready')
    expect(report.preferred.filter(branch => branch.status === 'blocked').map(branch => branch.label.split(' ')[0]))
      .toEqual([preferred])
  })

  it('isolates adaptive spawn and fork by both public entry and provider on the same registration', () => {
    const shared = 'tool-subagent:tool:subagent'
    const paths = dependencyImpact(graph, 'subagent:service:subagents').paths
      .filter(path => path.origin === 'desktop-app:composite:delegation')
    const spawn = 'subagent-spawn-in-process:provider:subagents'
    const fork = 'subagent-fork-in-process:provider:subagents'
    const targets = (operation: string) => paths.filter(path => path.steps[0]?.member?.operation === operation)
      .map(path => path.target).sort()
    expect(targets('subagent')).toEqual([spawn, shared])
    expect(targets('subagent_fork')).toEqual([fork, shared])
    const available = {
      ...facts, 'subagent:service:subagents': true, [spawn]: true, [fork]: true,
      'desktop-app:exposure:adaptive/tool-subagent': true, 'desktop-app:exposure:adaptive/tool-subagent-fork': true,
    }
    const resolve = (providerName: string, forkAvailable = true) => resolveComposition(graph, 'delegation', {
      required: ['subagent'], preferred: ['subagent_fork'],
      evidence: parseEvidence(JSON.stringify({
        facts: { ...available, [fork]: forkAvailable },
        toolPaths: [
          { ...toolPaths[0], definitionId: shared, name: 'subagent', providerName: 'spawn' },
          { ...toolPaths[0], definitionId: shared, name: 'subagent_fork', providerName,
            registration: { ...registration, instanceId: 6 } },
        ],
      })),
    })
    expect(resolve('fork').preferred[0]?.status).toBe('ready')
    for (const result of [resolve('spawn'), resolve('fork', false)]) {
      expect(result.status).toBe('ready')
      expect(result.preferred[0]?.status).toBe('blocked')
    }
  })

  it('checks automatic continuation against the live driver without requiring model tools or a subagent service', () => {
    const driver = 'goal-round-driver:driver:goal-round'
    const ready = {
      'agent:service:agents': true, 'session:service:sessions': true, 'goal:service:goals': true,
      'goal:service:goals.active': true, 'goal:service:goals.armed': true, 'goal:service:goals.roundAvailable': true,
    }
    const inspect = (state: string, scheduler?: boolean) => resolveComposition(graph, 'goal', {
      required: ['continue'], evidence: parseEvidence(JSON.stringify({
        facts: { ...ready, 'goal.schedulerReady': scheduler },
        participation: { observation, entries: [{ definitionId: driver, surface: 'agent', registration: { ...registration, state } }] },
      })),
    })
    expect(inspect('active').status).toBe('unknown')
    const active = inspect('active', true)
    expect(active.status).toBe('ready')
    const checks = active.required[0]?.children[0]?.children ?? []
    expect(checks.filter(row => row.label === 'goal:service:goals' && row.detail === 'background')).toHaveLength(1)
    expect(inspect('disposed', true).status).toBe('blocked')
    const paths = dependencyImpact(graph, 'session:service:sessions').paths.filter(path => path.origin === 'goal:composite:goal')
    expect(paths.map(path => path.target)).toEqual([driver])
    expect(resolveComposition(graph, 'goal', { required: ['inspect'], evidence: {
      facts: { 'session-projection:service:sessionProjections': true, 'goal:projection:goal': true },
    } }).status).toBe('ready')
  })

  it('separates job discovery, consuming reads and cancellation from producer admission', () => {
    const jobFacts = {
      ...facts, 'jobs:service:jobs': true, 'jobs:service:jobs.controller': false,
      'tool-jobs:tool:job_list': true, 'tool-jobs:tool:job_output': true, 'tool-jobs:tool:job_kill': true,
    }
    const resolve = (targetVisible?: boolean) => resolveComposition(graph, 'jobs', {
      required: ['list'], preferred: ['output', 'wait', 'kill'],
      evidence: { facts: { ...jobFacts, ...targetVisible === undefined ? {} : { 'jobs:service:jobs.targetVisible': targetVisible } } },
    })
    expect(resolve().status).toBe('ready')
    expect(resolve().preferred.map(row => row.status)).toEqual(['unknown', 'unknown', 'unknown'])
    expect(resolve(true).preferred.map(row => row.status)).toEqual(['ready', 'ready', 'ready'])
    const paths = dependencyImpact(graph, 'jobs:service:jobs').paths
      .filter(path => path.origin === 'tool-jobs:composite:jobs')
    expect(paths).toHaveLength(4)
    const reads = paths.filter(path => path.target === 'tool-jobs:tool:job_output')
    expect(Object.fromEntries(reads.map(({ steps }) => [steps[0]?.member?.operation, steps[0]?.member?.arguments])))
      .toEqual({ output: { wait: false }, wait: { wait: true } })
    expect(paths.filter(path => path.requirements.some(edge => edge.feature === 'targetVisible'))
      .map(path => path.steps[0]?.member?.operation).sort()).toEqual(['kill', 'output', 'wait'])
  })

  it('checks the calling Agent and engine for both workflow modes and the controller only for job delivery', () => {
    const workflow = 'tool-workflow:composite:workflow'
    // Background support must remain optional even when both catalogs derive from inject.
    const mount = graph.relations.filter(edge => edge.from === workflow && edge.relation === 'requires' && edge.phase === 'mount')
    expect(mount.map(edge => edge.to)).not.toContain('jobs:service:jobs')
    const paths = dependencyImpact(graph, 'jobs:service:jobs').paths.filter(path => path.origin === workflow)
    expect(paths.map(path => path.steps[0]?.member?.operation)).toEqual(['background'])
    expect(paths[0]?.steps[0]?.member?.arguments).toEqual({ run_in_background: true })
    const evidence = parseEvidence(JSON.stringify({
      facts: { ...facts, 'tools:service:tools.callingAgent': true, 'workflow:service:workflowEngine': true,
        'workflow.enableRunInBackground': true, 'jobs:service:jobs': true },
      toolPaths: [{ ...toolPaths[0], name: 'orchestrate', definitionId: 'tool-workflow:tool:workflow' }],
    }))
    const status = (operation: string, overrides = {}) => resolveComposition(graph, workflow, {
      required: [operation], evidence: { ...evidence, facts: { ...evidence.facts, ...overrides } },
    }).status
    expect(status('foreground')).toBe('ready')
    expect(status('background')).toBe('unknown')
    expect(status('background', { 'jobs:service:jobs.controller': true })).toBe('ready')
    for (const operation of ['foreground', 'background']) {
      for (const dependency of ['tools:service:tools.callingAgent', 'workflow:service:workflowEngine']) {
        expect(status(operation, { [dependency]: false })).toBe('blocked')
      }
    }
  })

  it('distinguishes memory input construction from operation-specific model calls', () => {
    const messages = dependencyImpact(graph, 'llm:protocol:message')
    expect(messages.references.some(edge => edge.usage?.source.endsWith('tool-memory/src/input/baseline.ts'))).toBe(true)
    expect(messages.paths).toEqual([])
    const llm = dependencyImpact(graph, 'llm:service:llm')
    const paths = llm.paths.filter(path => path.origin === 'tool-memory:composite:memory')
    expect(paths.map(path => path.steps[0]?.member?.operation)).toEqual(['extract'])
    expect(paths[0]?.requirements.some(edge => edge.binding === 'adapter')).toBe(true)
    expect(() => dependencyImpact(graph, 'tool-memory:composite:memory')).toThrow('Expected a service')
    expect(() => resolveComposition(graph, 'memory', { evidence: { facts: { 'llm:protocol:message': true } } }))
      .toThrow('Unknown contribution fact')
  })

  it('checks a new dispatch against the original adapter instance even after a route is reused', async () => {
    class Adapter extends LlmAdapter {
      async * stream(): AsyncIterable<StreamChunk> {
        throw new Error('Inspection must not run inference')
      }
    }
    const ctx = new Context()
    try {
      await ctx.plugin(LlmRuntime)
      const adapter = new Adapter()
      const id = 'tool-memory:model-use:extract'
      const handle = ctx.llm.registerAdapter(['local'], adapter, 'llm-mock:provider:llm')
      const entries = ctx.llm.inspectRegistrations()
      const { registryId, instanceId } = entries[0]!.registration
      const bindings = { [id]: { registryId, instanceId, route: 'local' } }
      const facts = { [id]: true, 'llm:service:llm': true }
      expect(resolveComposition(graph, id, { evidence: { facts } }).status).toBe('ready')
      expect(resolveComposition(graph, id, {
        evidence: parseEvidence(JSON.stringify({ facts, adapters: { observation, entries } })),
      }).status).toBe('unknown')
      const resolve = (rows = ctx.llm.inspectRegistrations()) => resolveComposition(graph, id, {
        evidence: parseEvidence(JSON.stringify({ facts, adapters: { observation, entries: rows, bindings } })),
      }).status
      expect(resolve()).toBe('ready')
      handle.replace([])
      expect(resolve()).toBe('blocked')
      handle.replace(['local'])
      expect(resolve()).toBe('ready')
      handle()
      expect(resolve(entries)).toBe('blocked')
      ctx.llm.registerAdapter(['local'], adapter, 'llm-mock:provider:llm')
      expect(resolve()).toBe('blocked')
      bindings[id].instanceId = ctx.llm.inspectRegistrations()[0]!.registration.instanceId
      expect(resolve()).toBe('ready')
    } finally {
      await ctx.fiber.dispose()
    }
  })

  it('requires a route and provider on the same instance and rejects incompatible snapshots', () => {
    const provider = 'llm-mock:provider:llm'
    const consumer = 'llm:composite:inference'
    const entry = { registration, definitionId: provider, routes: ['local'] }
    const binding = { registryId: 2, instanceId: 3, route: 'local' }
    const adapters = { observation, entries: [entry], bindings: { [consumer]: binding } }
    const base = { 'llm:service:llm': true, 'route.llm-mock': true }
    const resolve = (changes: object = {}, facts: object = base) => resolveComposition(graph, consumer, {
      evidence: parseEvidence(JSON.stringify({ adapters: { ...adapters, ...changes }, facts, toolPaths })),
    }).status
    expect(resolve()).toBe('ready')
    expect(resolve({}, { 'llm:service:llm': true })).toBe('unknown')
    expect(resolve({ entries: [] })).toBe('blocked')
    expect(resolve({ bindings: { [consumer]: { ...binding, registryId: 99 } } })).toBe('blocked')
    expect(resolve({ entries: [{ ...entry, definitionId: undefined }] })).toBe('unknown')
    expect(resolve({ entries: [{ ...entry, definitionId: 'llm-deepseek:provider:llm' }] },
      { ...base, 'route.llm-deepseek': false })).toBe('blocked')
    expect(() => resolve({ observation: { ...observation, stepId: 99 } })).toThrow('Mixed adapter')
    expect(() => resolve({ entries: [entry, entry] })).toThrow('Duplicate adapter instance')
    expect(() => resolve({ entries: [entry, { ...entry, registration: { ...registration, instanceId: 4 } }] }))
      .toThrow('Duplicate active adapter route')
    expect(() => resolve({ bindings: { typo: binding } })).toThrow('Unknown adapter binding')
    expect(() => resolve({}, { ...base, [provider]: true })).toThrow('Conflicting adapter')
    expect(() => resolve({ bindings: { [consumer]: { ...binding, route: '' } } })).toThrow()
  })

  it('keeps image and metadata dependencies local to their operations', () => {
    const evidence = parseEvidence(JSON.stringify({ toolPaths, facts: {
      ...facts, 'llm:service:llm.imageInput': false, 'fs:service:fs.supportsCompanionMetadata': false,
    } }))
    const report = resolveComposition(graph, 'workspace-reading', { required: ['read'], preferred: ['image', 'metadata'], evidence })
    expect(report.status).toBe('ready')
    expect(report.preferred.map(row => row.status)).toEqual(['blocked', 'blocked'])
    expect(resolveComposition(graph, 'workspace-reading', { required: ['image'], evidence }).status).toBe('blocked')
    const read = graph.paths.find(path => path.target === 'tool-fs:tool:read')
    const metadata = graph.paths.find(path => path.target === 'tool-fs:tool:file_metadata')
    expect(metadata?.steps[0]?.member?.arguments).toEqual({ action: 'read' })
    expect(read?.requirements.some(edge => edge.to === 'llm:service:llm')).toBe(false)
  })

  it('distinguishes missing observations, withdrawal and a matched installation', () => {
    const resolve = (entries: object[], batch = observation) => resolveComposition(graph, 'workspace-reading', {
      required: ['refresh'], evidence: parseEvidence(JSON.stringify({
        facts, toolPaths, participation: { observation: batch, entries },
      })),
    }).status
    expect(resolveComposition(graph, 'file-touch', { evidence: { facts } }).status).toBe('unknown')
    expect(resolve([context, feedback])).toBe('ready')
    expect(resolve([])).toBe('blocked')
    expect(resolve([feedback])).toBe('blocked')
    expect(resolve([context, { ...feedback, registration: { ...registration, fiberId: 7 } }])).toBe('blocked')
    expect(resolve([feedback, { ...context, registration: { ...registration, state: 'disposed' } }])).toBe('blocked')
    expect(() => resolve([context], { ...observation, viewerId: 9 })).toThrow('Mixed participation')
    expect(() => resolve([{ ...feedback, surface: 'agent' }])).toThrow('Unexpected participation surface')
    const evidence = parseEvidence(JSON.stringify({ facts: { [context.definitionId]: true }, participation: { observation, entries: [] } }))
    expect(() => resolveComposition(graph, 'workspace', { evidence })).toThrow('Conflicting participation')
  })

  it('rejects mislabeled effects and listeners removed from the owning source', () => {
    const source = "registerParticipation(ctx, 'tool-call-timeout-policy:policy:deadline', 'tools')"
    const check = (text: string) => checkParticipants('tool-call-timeout-policy', 'fixture.ts', text)
    expect(() => check('')).toThrow('Missing participation')
    expect(() => check(source)).toThrow('Missing listener')
    expect(() => check(source + '\n' + source)).toThrow('unique literal')
    expect(() => checkParticipants('other', 'fixture.ts', source)).toThrow('Undescribed')
    const effect = graph.definitions.find(item => item.id === feedback.definitionId)!
    expect(() => contributionGraph([{ ...effect, participation: { ...effect.participation!, events: [] } }], [])).toThrow('Invalid participation')
  })
})
