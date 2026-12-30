/** Task observation against real recordings and incomplete, conflicting cuts. */
import { readFileSync } from 'node:fs'
import { resolve } from 'node:path'
import { describe, expect, it } from 'vitest'
import { Context } from '@deepseek-ai/cordis'
import AgentRegistry from '@deepseek-ai/dsh-agent'
import AgentLoop from '@deepseek-ai/dsh-agent-loop'
import LlmRuntime, { createUserMessage } from '@deepseek-ai/dsh-llm'
import { brandString } from '@deepseek-ai/dsh-brand'
import SessionStore, { type SessionId } from '@deepseek-ai/dsh-session'
import SessionProjectionRegistry from '@deepseek-ai/dsh-session-projection'
import SystemPrompt from '@deepseek-ai/dsh-system-prompt'
import * as NativeToolRegistry from '@deepseek-ai/dsh-tool-registry-native'
import ToolRuntime from '@deepseek-ai/dsh-tools'
import { defineContentToolFixture } from '@deepseek-ai/dsh-tool-testkit'
import { MockAdapter, textResponse, toolCallResponse } from '../packages/core/agent-loop/tests/mock-adapter.ts'
import { feedbackLine, taskFeedback } from './task-feedback.ts'
import { inputLines, taskInputs } from './task-inputs.ts'
import { parseSessionHeader, parseSessionLog } from '@deepseek-ai/dsh-llm-replay'
import { observeTasks } from './task-observation.ts'
import { contributionGraph } from './contribution-model.ts'
import { bindingCatalog, taskBindings } from './task-bindings.ts'
import { bindingPins } from './task-binding-pins.ts'
import { auditTaskCorpus, filterResponsibilities, readTaskObservation, traceTasks } from './tasks.ts'

function recording(path: string): string {
  return readFileSync(resolve(import.meta.dirname, '../snapshots', path + '.v4.jsonl'), 'utf8')
}

const ptc = recording('session/ptc-turn/session')
const events = parseSessionLog(ptc)
const { id } = parseSessionHeader(ptc)

describe('recorded model inputs', () => {
  function inspect(path: string) {
    const text = recording(path)
    return taskInputs(parseSessionLog(text), parseSessionHeader(text).inheritedEventCount)
  }

  it('compares each environment entry without disclosing its text or inventing a missing tool list', () => {
    const rows = inspect('sdk/command-identity/session')
    expect(rows[1]).toMatchObject({
      seq: 38, previous: 16, tools: { status: 'unknown', items: [] },
      runtime: { seq: 36, previous: 9 },
    })
    expect(rows[1]!.runtime.items.map(item => [item.name, item.change])).toEqual([
      ['working-directory:current', 'retained'], ['sandbox:policy', 'changed'],
      ['approval:policy', 'changed'], ['subagent:identity', 'retained'],
    ])
    expect(inputLines(rows[1]!)).toContain('changed "sandbox:policy" @36')
    expect(JSON.stringify(rows)).not.toMatch(/"text":|"value":|"parameters":|\{\{cwd\}\}/)
  })

  it('uses the inherited request for comparison without recounting it', () => {
    const rows = inspect('sdk/subagent-fork-in-process/session.1')
    expect(rows).toHaveLength(1)
    expect(rows[0]).toMatchObject({ inheritedBaseline: true, previous: 14, seq: 30 })
    expect(rows[0]!.runtime.items).toContainEqual({ name: 'subagent:identity', change: 'changed', origin: 28 })
    expect(inputLines(rows[0]!)).toContain('inherited 14')
  })

  it('tracks section retirement and tool name changes independently', () => {
    const rows = inspect('session/advanced-toolchain-scoped/session')
    expect(rows[1]!.tools.items).toContainEqual({ name: 'run_code', change: 'added', origin: 19 })
    expect(rows[2]!.system.items).toContainEqual({ name: 'tools:sdk', change: 'removed', origin: 18 })
    expect(rows[2]!.tools.items).toContainEqual({ name: 'run_code', change: 'removed', origin: 19 })
    expect(inspect('session/office-render-tools-ptc/session')[0]!.system.status).toBe('unknown')
  })

  it('distinguishes explicit clearing from an unstructured context and compares attempts in the same step', () => {
    const retry = inspect('sdk/inline-image-prompt/session')
    expect(retry[1]).toMatchObject({ seq: 17, previous: 14, step: retry[0]!.step, turn: retry[0]!.turn })
    const log = parseSessionLog(recording('sdk/command-identity/session'))
    const changed = log[36]!
    if (changed.type !== 'user/message' || changed.data.source.kind !== 'runtime-context') throw new Error('Expected runtime context')
    const source = changed.data.source
    if (source.form !== 'snapshot') throw new Error('Expected named sections')
    const cleared = log.map(event => event === changed
      ? { ...changed, data: { ...changed.data, source: { ...source, sections: [] } } } : event)
    const runtime = taskInputs(cleared, 0)[1]!.runtime
    expect(runtime.status).toBe('empty')
    expect(runtime.items.map(item => item.change)).toEqual(['removed', 'removed', 'removed', 'removed'])
    const opaque = log.map(event => event === changed
      ? { ...changed, data: { ...changed.data, source: { kind: 'runtime-context' as const } } } : event)
    expect(taskInputs(opaque, 0)[1]!.runtime).toMatchObject({ status: 'unknown', items: [] })
  })
})

describe('tool feedback in the next recorded request', () => {
  it('links file edits and reports only the hunk count, including after the final request is cut off', () => {
    const log = parseSessionLog(recording('session/fs-edit/session'))
    const row = taskFeedback(log, 0).find(item => item.name === 'edit')!
    expect(row).toMatchObject({
      request: 18, call: 19, result: 20, error: false, reported: { kind: 'edit', reportedHunks: 1 },
      next: { seq: 23 }, feedback: 'in-history',
    })
    expect(feedbackLine(row)).toContain('input @#23')
    expect(JSON.stringify(row)).not.toMatch(/oldText|newText|file_path|arguments/)
    expect(taskFeedback(log.slice(0, 21), 0).at(-1)).toMatchObject({ feedback: 'no-next-request', next: null })
    expect(taskFeedback(log.slice(0, 20), 0).at(-1)).toMatchObject({ gap: 'missing-result' })
    expect(taskFeedback(log, log.length)).toEqual([])
  })

  it('retains a recovered error without a call record, and separates later compaction from first delivery', () => {
    const recovery = taskFeedback(parseSessionLog(recording('sdk/tool-scheduler-recovery/session')), 0)
    expect(recovery.find(row => row.callId === 'scheduler-unstarted')).toMatchObject({
      call: null, result: 20, error: true, next: { seq: 28 }, feedback: 'in-history',
    })
    const compacted = taskFeedback(parseSessionLog(recording('session/model-switch-compaction/session')), 0)
    expect(compacted).toHaveLength(2)
    expect(compacted[0]).toMatchObject({ result: 18, next: { seq: 22 }, feedback: 'in-history', replacements: [30, 33] })
  })

  it('refuses repeated, mismatched and out-of-order call evidence', () => {
    const log = parseSessionLog(recording('session/fs-edit/session'))
    const call = log[19]!
    if (call.type !== 'tool/call') throw new Error('Expected edit call')
    const duplicate = log.map(event => event.seq === 14 ? { ...call, seq: event.seq } : event)
    expect(taskFeedback(duplicate, 0).at(-1)).toMatchObject({ gap: 'ambiguous' })
    const wrong = log.map(event => event === call ? { ...call, data: { ...call.data, name: 'other' } } : event)
    expect(taskFeedback(wrong, 0).at(-1)).toMatchObject({ gap: 'conflicting-call' })
    const late = log.map(event => event.seq === 19 ? { ...log[21]!, seq: event.seq }
      : event.seq === 21 ? { ...call, seq: event.seq } : event)
    expect(taskFeedback(late, 0).at(-1)).toMatchObject({ gap: 'conflicting-result' })
  })

  it('compares declarations for ordinary and temporary selections in the native registry', async () => {
    const ctx = new Context()
    try {
      await ctx.plugin(LlmRuntime)
      await ctx.plugin(SessionStore)
      await ctx.plugin(SessionProjectionRegistry)
      await ctx.plugin(SystemPrompt)
      await ctx.plugin(ToolRuntime)
      await ctx.plugin(NativeToolRegistry, { onDemand: true })
      await ctx.plugin(AgentRegistry)
      await ctx.plugin(AgentLoop, { agents: [] })
      const selection = { tools: ['other'], releaseTools: ['lookup'], ttlSeconds: 300 }
      ctx.llm.registerAdapter(['mock'], new MockAdapter([
        toolCallResponse('first', 'load_tools', { tools: ['lookup'] }),
        toolCallResponse('repeat', 'load_tools', { tools: ['lookup'] }),
        toolCallResponse('preview', 'load_tools', { action: 'preview', ...selection }),
        toolCallResponse('apply', 'load_tools', { action: 'apply', ...selection }),
        toolCallResponse('verify', 'load_tools', { action: 'verify' }),
        toolCallResponse('rollback', 'load_tools', { action: 'rollback' }),
        toolCallResponse('release', 'load_tools', { tools: ['lookup'], action: 'release' }),
        toolCallResponse('late', 'lookup', {}),
        textResponse('done'),
      ]))
      const agent = await ctx.agentLoop.create(brandString<SessionId>('feedback'), { provider: 'mock', model: 'mock' })
      for (const name of ['lookup', 'other']) ctx.tools.register({
        ...defineContentToolFixture({
          name, description: 'Look up a value', parameters: {},
          execute: async () => [{ type: 'text', text: 'unused' }],
        }),
        loading: { mode: 'on-demand', summary: 'Look up a value' },
      })
      agent.followup(createUserMessage({ source: { kind: 'user' }, content: [{ type: 'text', text: 'start' }] }))
      await agent.whenIdle()
      const rows = taskFeedback(agent.session.snapshotEvents(), 0)
      const inputs = taskInputs(agent.session.snapshotEvents(), 0)
      expect(inputs.map(row => row.tools.items.find(item => item.name === 'lookup')?.change))
        .toEqual([undefined, 'added', 'retained', 'retained', 'removed', undefined, 'added', 'removed', undefined])
      expect(rows.map(row => 'gap' in row ? row.gap : row.reported)).toEqual([
        { kind: 'load_tools', action: 'load', tools: [{ name: 'lookup', before: false, after: true }] },
        { kind: 'load_tools', action: 'load', tools: [] },
        { kind: 'load_tools', action: 'preview', tools: [] },
        { kind: 'load_tools', action: 'apply', tools: [
          { name: 'other', change: 'load', before: false, after: true },
          { name: 'lookup', change: 'release', before: true, after: false },
        ] },
        { kind: 'load_tools', action: 'verify', tools: [] },
        { kind: 'load_tools', action: 'rollback', tools: [
          { name: 'lookup', change: 'load', before: false, after: true },
          { name: 'other', change: 'release', before: true, after: false },
        ] },
        { kind: 'load_tools', action: 'release', tools: [{ name: 'lookup', before: true, after: false }] },
        undefined,
      ])
      expect(rows.at(-1)).toMatchObject({ feedback: 'in-history', code: 'UNKNOWN_TOOL', error: true })
    } finally {
      await ctx.fiber.dispose()
    }
  })
})

describe('offline task bindings', () => {
  const pin = bindingPins()
  const catalog = contributionGraph(['shell', 'persistent'].map(owner => ({
    owner, key: 'bash', kind: 'tool', packageVersion: '1', description: 'Shell', source: 'index.ts',
  })), [])

  function inspect(path: string, query?: string) {
    const text = recording(path)
    const graph = readTaskObservation(text)
    return taskBindings(graph, parseSessionLog(text), bindingCatalog(catalog, query),
      index => pin(`snapshots/${path}.v4.jsonl`, index))
  }

  it('keeps the assistant choice separate from program calls and both same-name candidates', () => {
    const { bindings } = inspect('session/ptc-turn/session')
    expect(bindings.map(row => row.origin)).toEqual(['assistant', 'program', 'program'])
    expect(bindings[0]).toMatchObject({ requestSeq: 13, name: 'run_code', listedAtRoot: true })
    const reverse = inspect('session/ptc-turn/session', 'shell:tool:bash')
    expect(reverse.bindings).toEqual(bindings.slice(1))
    expect(reverse.bindings[0]).toMatchObject({
      listedAtRoot: false, gap: 'ambiguous', registration: null, selectedDefinition: null,
      direct: ['persistent:tool:bash', 'shell:tool:bash'],
    })
    expect(reverse.bindings[0]?.targets).toHaveLength(1)
    expect(reverse.bindings[0]?.targets).not.toEqual(reverse.bindings[1]?.targets)
    expect(() => bindingCatalog(catalog, 'missing')).toThrow('Unknown contribution')
  })

  it('retains a requested block without an observed invocation and a filtered child call', () => {
    const recovery = inspect('sdk/tool-scheduler-recovery/session')
    expect(recovery.bindings.find(row => row.callId === 'scheduler-unstarted'))
      .toMatchObject({ name: 'todo_write', origin: 'assistant', outcome: 'unmatched', targets: [] })
    const child = inspect('session/subagent-tool-filter/session.1')
    expect(child.bindings.find(row => row.name === 'write'))
      .toMatchObject({ listedAtRoot: false, error: 'UNKNOWN_TOOL', selectedDefinition: null })
  })

  it('retains only one job origin under a subject filter and excludes inherited choices', () => {
    const graph = readTaskObservation(ptc)
    const job = graph.nodes.find(node => node.kind === 'job')!
    const result = taskBindings(graph, events, bindingCatalog(catalog), undefined, traceTasks(graph, job.ref, 'from'))
    expect(result.bindings.map(row => row.targets)).toEqual([[job.ref]])
    expect(result.attempts).toEqual([])
    const inherited = observeTasks(id, events, events.length)
    expect(taskBindings(inherited, events, bindingCatalog(catalog))).toEqual({ attempts: [], bindings: [] })
  })

  it('avoids assigning an unrelated assistant message or a repeated call ID to a dispatch', () => {
    const call = events.find(event => event.type === 'tool/call')!
    const cut = events.filter(event => event.type !== 'assistant/message')
    const result = taskBindings(observeTasks(id, cut, 0), cut, bindingCatalog(catalog))
    expect(result.bindings[0]?.origin).toBe('unattributed')
    const repeated = [...events, { ...call, seq: events.at(-1)!.seq }]
    const duplicate = taskBindings(observeTasks(id, repeated, 0), repeated, bindingCatalog(catalog))
    expect(duplicate.bindings.filter(row => row.origin === 'unattributed')).toHaveLength(2)
  })
})

describe('task observation', () => {
  it('separates the exact dispatch from job ownership, access checks and teardown', () => {
    const graph = readTaskObservation(ptc)
    const owned = filterResponsibilities(graph, `session:${id}`, 'owner')
    expect(owned.nodes.map(item => item.kind)).toEqual(['job', 'job'])
    const job = owned.nodes[0]!
    const rows = traceTasks(graph, job.ref, 'to').responsibilities
    expect(rows.every(row => row.subject === job.ref)).toBe(true)
    expect(rows[0]?.actor).toMatch(/^dispatch:/)
    expect(rows).toMatchObject([
      { role: 'initiator', basis: 'recorded' },
      { role: 'owner', actor: `session:${id}`, basis: 'recorded' },
      { role: 'control', rule: 'job-owner', basis: 'policy' },
      { role: 'cleanup', actor: 'jobs:service:jobs', basis: 'policy' },
    ])
    expect(() => filterResponsibilities(graph, 'session:other')).toThrow('No matching')
    expect(observeTasks('other', events, 0).responsibilities.filter(row => row.subject.startsWith('job:'))).toEqual([])
    const start = events.find(event => event.type === 'job/registered')!
    expect(observeTasks(id, [start, start], 0).responsibilities).toEqual([])
  })

  it('keeps lead-only reassignment separate from per-revision assignee actions', () => {
    const graph = readTaskObservation(recording('session/team-task-inbox/session'))
    const task = traceTasks(graph, 'task-1', 'from')
    const assigned = filterResponsibilities(task, undefined, 'assignee')
    const actor = assigned.responsibilities[0]!.actor
    expect(assigned.nodes.map(node => node.key)).toEqual(['2', '3'])
    const controls = filterResponsibilities(task, actor, 'control').responsibilities
    expect(controls).toMatchObject([{ rule: 'team-assignee' }, { rule: 'team-assignee' }])
    expect(controls[0]?.role === 'control' && controls[0].operations).toContain('complete')
    expect(controls[1]?.role === 'control' && controls[1].operations).toContain('reopen')
    expect(controls.some(row => row.role === 'control' && row.operations.includes('reassign'))).toBe(false)
    const lead = filterResponsibilities(task, `session:${graph.session}`, 'control')
    expect(lead.responsibilities.filter(row => row.role === 'control' && row.operations.includes('reassign'))).toHaveLength(2)
  })

  it('does not derive a caller or recipient from workflow parentage or cleanup', () => {
    const graph = readTaskObservation(recording('session/workflow-run/session'))
    const run = graph.nodes.find(node => node.kind === 'workflow')!
    const trace = traceTasks(graph, run.ref, 'from')
    expect(trace.responsibilities.filter(row => row.subject === run.ref).map(row => row.role)).toEqual(['parent', 'cleanup'])
    expect(filterResponsibilities(trace, undefined, 'executor').nodes[0]?.kind).toBe('member')
    expect(() => filterResponsibilities(trace, undefined, 'recipient')).toThrow('No matching')
    const delegated = readTaskObservation(recording('sdk/subagent-continuable/session'))
    expect(delegated.responsibilities).toEqual(expect.arrayContaining([
      expect.objectContaining({ role: 'recipient', actor: `session:${delegated.session}`, basis: 'recorded' }),
      expect.objectContaining({ role: 'control', rule: 'live-ancestor', basis: 'policy' }),
    ]))
  })

  it('retains all nested starts and follows one job back to its own dispatch', () => {
    const graph = readTaskObservation(ptc)
    const root = graph.nodes.find(node => node.kind === 'call')!
    const forward = traceTasks(graph, root.key, 'from')
    const jobs = forward.nodes.filter(node => node.kind === 'job')
    expect(jobs.map(job => job.state)).toEqual(['completed', 'completed'])
    expect(forward.edges.filter(edge => edge.relation === 'root-of')).toHaveLength(2)
    const reverse = traceTasks(graph, jobs[0]!.ref, 'to')
    expect(reverse.nodes.map(node => node.kind)).toEqual(['step', 'call', 'dispatch', 'job'])
    expect(reverse.nodes.at(-1)?.evidence.map(item => item.event)).toEqual(['job/registered', 'job/settled'])
    expect(reverse.gaps).toEqual([])
    expect(() => traceTasks(graph, 'absent', 'from')).toThrow('found 0')
  })

  it('keeps repeated call IDs ambiguous and refuses implicit source selection', () => {
    const call = events.find(event => event.type === 'tool/call')!
    const graph = observeTasks(id, [...events, { ...call, seq: events.at(-1)!.seq }], 0)
    expect(graph.edges.some(edge => edge.relation === 'root-of')).toBe(false)
    expect(graph.gaps.some(gap => gap.reason === 'ambiguous')).toBe(true)
    expect(() => traceTasks(graph, call.data.callId, 'from')).toThrow('found 2')
  })

  it('distinguishes unresolved, conflicting, foreign and reversed job records', () => {
    const start = events.find(event => event.type === 'job/registered')!
    const end = events.find(event => event.type === 'job/settled')!
    const partial = observeTasks(id, [start], 0)
    expect(partial.gaps.map(gap => gap.relation)).toEqual(['settlement', 'root-of', 'started'])
    const foreign = observeTasks('another-session', [start, end], 0)
    expect(foreign.edges).toEqual([])
    expect(foreign.gaps.every(gap => gap.reason === 'foreign-owner')).toBe(true)
    const reversed = observeTasks(id, [{ ...end, seq: start.seq }, { ...start, seq: end.seq }], 0)
    expect(reversed.gaps.some(gap => gap.reason === 'out-of-order')).toBe(true)
    const duplicate = observeTasks(id, [start, end, end], 0)
    expect(duplicate.nodes[0]?.state).toBeUndefined()
    expect(duplicate.gaps.some(gap => gap.reason === 'ambiguous')).toBe(true)
  })

  it('uses the decoded inherited cut and keeps evidence at original offsets', () => {
    const graph = readTaskObservation(recording('sdk/subagent-fork-in-process/session.1'))
    expect(graph.inheritedEventCount).toBeGreaterThan(0)
    expect(graph.nodes.length).toBeGreaterThan(0)
    expect(graph.nodes.flatMap(node => node.evidence).every(item => item.seq >= graph.inheritedEventCount)).toBe(true)
    expect(observeTasks(id, events, events.length).nodes).toEqual([])
    expect(() => readTaskObservation('invalid')).toThrow()
  })

  it('separates settlement, producer acknowledgement and cleanup', () => {
    const start = events.find(event => event.type === 'job/registered')!
    const end = events.find(event => event.type === 'job/settled')!
    const partial = observeTasks(id, [start], 0)
    expect(partial.nodes[0]?.lifecycle).toMatchObject({ phase: 'started', outcome: 'unknown', cleanup: 'unknown' })
    const forced = observeTasks(id, [start, {
      ...end, data: { ...end.data, status: 'failed', cause: 'teardown', producerReported: false },
    }], 0)
    const job = forced.nodes[0]?.lifecycle
    expect(job).toMatchObject({ phase: 'settled', outcome: 'failed', cleanup: 'unknown', delivery: 'unknown', objective: 'unknown' })
    expect(job?.history.at(-1)).toMatchObject({ raw: 'failed', cause: 'teardown', producerReported: false })
    const killed = readTaskObservation(recording('session/bash-startup-timeout/session'))
    expect(killed.nodes.find(node => node.kind === 'job')?.lifecycle.outcome).toBe('cancelled')
  })

  it('counts execution results once across surface replacement and rejects a second append', () => {
    const graph = readTaskObservation(recording('session/model-switch-compaction/session'))
    const call = graph.nodes.find(node => node.key === 'call_compaction_history')!
    expect(call.lifecycle.history.map(item => item.phase)).toEqual(['started', 'settled'])
    expect(call.lifecycle.outcome).toBe('succeeded')
    const result = events.find(event => event.type === 'tool/result')!
    const duplicate = observeTasks(id, [...events, result], 0)
    const root = duplicate.nodes.find(node => node.kind === 'call')!
    expect(root.lifecycle.outcome).toBe('unknown')
    expect(duplicate.gaps).toContainEqual(expect.objectContaining({ ref: root.ref, reason: 'ambiguous' }))
    expect(duplicate.nodes.find(node => node.kind === 'dispatch')?.lifecycle.outcome).toBe('succeeded')
  })

  it('records child notices without promoting a member outcome or inferring a missing reason', () => {
    const log = parseSessionLog(recording('sdk/subagent-continuable/session'))
    const notice = log.find(event => event.type === 'user/message' && event.data.source.kind === 'subagent-settled')
    if (notice?.type !== 'user/message' || notice.data.source.kind !== 'subagent-settled') throw new Error('Missing notice')
    const { kind, form, senderSessionId, summary } = notice.data.source
    const historical: typeof notice.data.source = { kind, form, senderSessionId, summary }
    const graph = observeTasks(id, [notice, {
      ...notice, seq: log.at(-1)!.seq,
      data: { ...notice.data, source: historical },
    }], 0)
    const child = graph.nodes[0]?.lifecycle
    expect(child?.history.map(item => item.outcome)).toEqual(['succeeded', 'unknown'])
    expect(child?.delivery).toBe('notice-received')
  })

  it('retains the distinction between revisions, rounds and assignments', () => {
    const goal = readTaskObservation(recording('sdk/goal-rounds/session'))
    expect(goal.nodes.filter(node => node.kind === 'goal')).toHaveLength(1)
    expect(goal.nodes.find(node => node.kind === 'goal')?.lifecycle.history.map(item => item.objective))
      .toEqual(['unknown', 'complete'])
    expect(goal.edges.filter(edge => edge.relation === 'revised')).toHaveLength(2)
    const rounds = goal.edges.filter(edge => edge.relation === 'admitted')
    expect(rounds).toHaveLength(2)
    expect(rounds[0]?.from).toBe(rounds[1]?.from)
    const team = readTaskObservation(recording('session/team-task-inbox/session'))
    const task = traceTasks(team, 'task-1', 'from')
    expect(task.nodes.find(node => node.kind === 'team-task')?.lifecycle.history.map(item => item.phase))
      .toEqual(['pending', 'active', 'settled'])
    expect(task.nodes.filter(node => node.kind === 'task-revision')).toHaveLength(3)
    expect(task.nodes.some(node => node.kind === 'child')).toBe(true)
    expect(task.nodes.some(node => node.kind === 'call')).toBe(false)
  })

  it('traces each presented file back to the call that delivered it', () => {
    const call = events.find(event => event.type === 'tool/call')!
    const presented = {
      type: 'deliverables/presented',
      seq: events.at(-1)!.seq + 1,
      time: events.at(-1)!.time + 1,
      data: {
        turn: call.data.turn,
        callId: call.data.callId,
        files: [{ path: 'report.txt', description: 'delivered report' }],
      },
    } as Parameters<typeof observeTasks>[1][number]
    const graph = observeTasks(id, [...events, presented], 0)
    const artifact = graph.nodes.find(node => node.kind === 'artifact')!
    expect(artifact.lifecycle).toMatchObject({ delivery: 'presented', objective: 'unknown', outcome: 'unknown' })
    const trace = traceTasks(graph, artifact.ref, 'to')
    expect(trace.edges.map(edge => edge.relation)).toContain('presented')
    expect(trace.edges.filter(edge => edge.relation === 'included')).toHaveLength(1)
    expect(trace.gaps).toEqual([])
  })

  it('rejects conflicting membership records in one run', () => {
    const log = parseSessionLog(recording('session/workflow-run/session'))
    const member = log.find(event => event.type === 'tool-workflow/agent-start')!
    const graph = observeTasks(id, [...log, member], 0)
    expect(graph.gaps.some(gap => gap.relation === 'child' && gap.reason === 'ambiguous')).toBe(true)
    expect(graph.edges.some(edge => edge.relation === 'child')).toBe(false)
  })

  it('joins members by run and sequence without inferring a workflow caller', () => {
    const graph = readTaskObservation(recording('session/workflow-run/session'))
    const run = graph.nodes.find(node => node.kind === 'workflow')!
    expect(run.lifecycle).toMatchObject({ outcome: 'succeeded', cleanup: 'attempted', objective: 'unknown' })
    const log = parseSessionLog(recording('session/workflow-run/session'))
    const end = log.find(event => event.type === 'tool-workflow/run-end')!
    const duplicate = observeTasks(id, [...log, end], 0)
    expect(duplicate.nodes.find(node => node.kind === 'workflow')?.lifecycle.outcome).toBe('unknown')
    const trace = traceTasks(graph, run.ref, 'from')
    expect(trace.nodes.map(node => node.kind).sort()).toEqual(['child', 'member', 'workflow'])
    expect(trace.edges.map(edge => edge.relation)).toEqual(['participated', 'child'])
    expect(trace.nodes.find(node => node.kind === 'member')?.evidence).toHaveLength(2)
    expect(trace.gaps).toMatchObject([{ ref: run.ref, relation: 'origin', reason: 'unrecorded' }])
    expect(graph.edges.some(edge => edge.to === run.ref)).toBe(false)
  })

  it('reports incompatible retired recordings separately and covers the v4 research baseline', () => {
    let observed = 0
    const audit = auditTaskCorpus((_path, graph, log) => {
      for (const row of taskFeedback(log, graph.inheritedEventCount)) {
        if ('feedback' in row && row.feedback === 'in-history') observed++
      }
    })
    expect(audit.scanned).toBeGreaterThanOrEqual(316)
    expect(observed).toBeGreaterThanOrEqual(667)
    expect(audit.rejected.filter(row => !row.retired)).toEqual([])
    expect(audit.totals['settled']).toBeGreaterThanOrEqual(76)
    expect(audit.totals['roots']).toBeGreaterThanOrEqual(68)
    expect(audit.totals['multiJobRoots']).toBeGreaterThanOrEqual(8)
    expect(audit.totals['nestedJobs']).toBeGreaterThanOrEqual(32)
  }, 30000)
})
