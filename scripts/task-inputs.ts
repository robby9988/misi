/** Compare the inputs of consecutive recorded requests without exporting prompt bodies. */
import type { SessionEvent } from '@deepseek-ai/dsh-session'
import { foldSessionSurface } from '@deepseek-ai/dsh-session-query'
import { sectionAdmissionsDefinition, type SectionAdmissions } from '../packages/core/system-prompt/src/projection.ts'

type Entry = { name: string; seq: number; value: string | undefined }
type Snapshot = { seq: number; entries: Entry[] | undefined }
type Change = 'present' | 'added' | 'retained' | 'changed' | 'unknown' | 'removed'

function compare(current: Snapshot | undefined, prior: Snapshot | undefined) {
  const seq = current?.seq ?? null
  const previous = prior?.seq ?? null
  if (!current?.entries) return { seq, previous, status: 'unknown', items: [] }
  const before = new Map(prior?.entries?.map(entry => [entry.name, entry]))
  const items = current.entries.map<{ name: string; change: Change; origin: number }>(({ name, value, seq: origin }) => {
    const old = before.get(name)
    before.delete(name)
    let change: Change
    if (!prior?.entries) change = 'present'
    else if (!old) change = 'added'
    else if (old.seq === origin) change = 'retained'
    else if (value === undefined || old.value === undefined) change = 'unknown'
    else change = old.value === value ? 'retained' : 'changed'
    return { name, change, origin }
  })
  for (const old of before.values()) items.push({ name: old.name, change: 'removed', origin: old.seq })
  return { seq, previous, status: current.entries.length ? 'known' : 'empty', items }
}

/**
 * Recover the last visible runtime snapshot, admitted system sections and declared tool names.
 * @param events - Contiguous Session log including inherited history.
 * @param inherited - Number of inherited events to use as a baseline only.
 * @returns Local assistant settlements compared with the preceding settlement, including a fork baseline.
 */
export function taskInputs(events: readonly SessionEvent[], inherited: number) {
  const shadowed = new Map(foldSessionSurface(events).replacements.map(item => [item.seq, item.shadowedSeqs]))
  const runtime = new Map<number, Snapshot>()
  const origins = new Map<string, number>()
  let state: SectionAdmissions = { sections: [], complete: false, needsRebuild: false }
  let system: Snapshot | undefined
  let tools: Snapshot | undefined
  let previous: { seq: number; runtime: Snapshot | undefined; system: Snapshot | undefined; tools: Snapshot | undefined } | undefined
  const rows = []
  for (const event of events) {
    const { seq } = event
    for (const hidden of shadowed.get(seq) ?? []) runtime.delete(hidden)
    state = sectionAdmissionsDefinition.apply(state, event)
    if (event.type === 'system/message') {
      const source = event.data.message.source
      if (source.reset || !source.sections) origins.clear()
      for (const section of source.sections ?? []) origins.set(section.name, seq)
      system = {
        seq,
        entries: state.needsRebuild ? undefined : state.sections.map(section => ({
          name: section.name, seq: origins.get(section.name) ?? seq,
          value: section.text.includes('{{system}}') ? undefined : JSON.stringify([section.order, section.text]),
        })),
      }
    }
    if (event.type === 'user/message' && event.data.source.kind === 'runtime-context') {
      const source = event.data.source
      runtime.set(seq, {
        seq,
        entries: source.form === 'snapshot'
          ? source.sections.map(({ name, text }) => ({ name, seq, value: text })) : undefined,
      })
    }
    if (event.type === 'request/header') {
      tools = { seq, entries: event.data.header.tools?.map(({ name }) => ({ name, seq, value: name })) }
    }
    if (event.type !== 'assistant/attempt' && !(event.type === 'assistant/message' && event.surfaceOp === 'append')) continue
    const latest = [...runtime.values()].at(-1)
    const effective = state.needsRebuild && system ? { seq: system.seq, entries: undefined } : system
    if (seq >= inherited) {
      rows.push({
        seq, turn: event.data.turn, step: event.data.step, previous: previous?.seq ?? null,
        inheritedBaseline: previous !== undefined && previous.seq < inherited,
        runtime: compare(latest, previous?.runtime),
        system: compare(effective, previous?.system),
        tools: compare(tools, previous?.tools),
      })
    }
    previous = { seq, runtime: latest, system: effective, tools }
  }
  return rows
}

/**
 * Show changed names and evidence sequences while keeping unchanged lists compact.
 * @param row - One local request observation.
 * @returns Text summary for the task CLI.
 */
export function inputLines(row: ReturnType<typeof taskInputs>[number]): string {
  const baseline = row.inheritedBaseline ? 'inherited' : 'previous'
  const lines = [`#${row.seq} turn ${row.turn} step ${row.step} · ${baseline} ${row.previous ?? 'none'}`]
  for (const kind of ['runtime', 'system', 'tools'] as const) {
    const group = row[kind]
    const changes = group.items.filter(item => item.change !== 'retained')
    const retained = group.items.length - changes.length
    const prior = group.previous === null ? '' : ` ← @${group.previous}`
    const count = group.status === 'unknown' ? '' : ` · ${retained} retained`
    lines.push(`  ${kind} @${group.seq ?? '?'}${prior} ${group.status}${count}`)
    for (const item of changes) lines.push(`    ${item.change} ${JSON.stringify(item.name)} @${item.origin}`)
  }
  return lines.join('\n')
}
