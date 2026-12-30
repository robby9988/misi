/** Per-step dispatch evidence, collected only while a host requests it. @module */
import type { ToolDefinition, ToolExecution } from './contracts.ts'
import type { ToolProvisionPath, ToolsService } from './index.ts'
import type { ToolStep } from './step.ts'
import { randomUUID } from '@deepseek-ai/dsh-util-crypto'

/** Exact body entry, distinct from a requested, denied or short-circuited call. */
export interface ToolBinding {
  readonly callId: ToolExecution['callId']
  readonly rootCallId: ToolExecution['callId']
  readonly name: string
  readonly consumer: 'program' | 'direct'
  readonly paths: readonly ToolProvisionPath[]
  readonly identity: 'exact' | 'ambiguous' | 'unknown'
  readonly acquisition?: { readonly id: string; readonly shared: boolean }
}

const traces = new WeakMap<ToolStep, Set<ToolBinding[]>>()
const acquisitions = new WeakMap<AbortSignal, string>()

/**
 * Observe body entries for an exact captured step until disposed.
 * @param step - Agent step shared with nested program dispatch.
 * @returns The detached records and an idempotent cleanup handle.
 */
export function traceToolBindings(step: ToolStep): { snapshot: () => ToolBinding[]; [Symbol.dispose](): void } {
  const streams = traces.get(step) ?? new Set<ToolBinding[]>()
  const records: ToolBinding[] = []
  streams.add(records)
  traces.set(step, streams)
  return {
    snapshot: () => structuredClone(records),
    [Symbol.dispose]() {
      streams.delete(records)
      if (!streams.size && traces.get(step) === streams) traces.delete(step)
    },
  }
}

/**
 * Capture the rechecked definition before the producer can withdraw it.
 * @param tools - Service owning the current pipeline.
 * @param exec - Accepted invocation.
 * @param tool - Definition returned by the final lookup.
 * @returns Optional recorder for shared acquisition membership.
 */
export function recordDispatch(
  tools: ToolsService, exec: ToolExecution, tool: ToolDefinition,
): ((signal: AbortSignal, shared: boolean) => void) | undefined {
  const step = exec.toolStep
  if (!step || step.agent !== exec.agent) return
  const streams = traces.get(step)
  if (!streams) return
  let paths: ToolProvisionPath[] = []
  try {
    paths = tools.inspectDispatch(step, tool)
  } catch {
    // Diagnostics must not turn a failing optional source listing into a tool failure.
    paths = []
  }
  const record: ToolBinding = {
    callId: exec.callId, rootCallId: exec.rootCallId, name: exec.name,
    consumer: exec.parent ? 'program' : 'direct', paths,
    identity: paths.length === 1 ? 'exact' : paths.length ? 'ambiguous' : 'unknown',
  }
  for (const stream of streams) stream.push(record)
  return (signal: AbortSignal, shared: boolean) => {
    const id = acquisitions.get(signal) ?? randomUUID()
    acquisitions.set(signal, id)
    Object.assign(record, { acquisition: { id, shared } })
  }
}
