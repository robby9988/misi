/** Per-agent runs of identical direct tool calls, including denied attempts. */

import type { Agent } from '@deepseek-ai/dsh-agent'
import type { ToolExecution, ToolExecutionResult } from '@deepseek-ai/dsh-tools'
import type { Config } from '../index.ts'

/** Full call identity at a reminder threshold, before any display truncation. */
export interface Repeat {
  toolName: string
  count: number
  canonical: string
  firstThreshold: boolean
}

/** One agent's consecutive-repeat chain: the last tracked call's identity key and its run length. */
interface Chain {
  key: string
  count: number
}

/**
 * Deep key-sort of a parsed-JSON value so two argument objects that differ
 * only in property order canonicalize identically. Arguments reach the guard
 * as the loop's `JSON.parse` output (or its raw-string fallback for malformed
 * argument JSON), so JSON's value domain is the whole input domain — no
 * bigint, cycle, or `undefined` handling exists because no input path can
 * produce them.
 */
function sortJsonValue(value: unknown): unknown {
  if (Array.isArray(value)) return value.map(sortJsonValue)
  if (value !== null && typeof value === 'object') {
    const record = value as Record<string, unknown>
    const sorted: Record<string, unknown> = {}
    for (const key of Object.keys(record).sort()) {
      sorted[key] = sortJsonValue(record[key])
    }
    return sorted
  }
  return value
}

/** Canonical string form of a call's arguments: deep key-sort, then stringify. */
function canonicalize(argumentsValue: unknown): string {
  return JSON.stringify(sortJsonValue(argumentsValue))
}

/** Compile one `*`-wildcard pattern to an anchored RegExp (every other regex metacharacter is matched literally). */
function wildcardToRegExp(pattern: string): RegExp {
  const escaped = pattern.replace(/[|\\{}()[\]^$+?.]/g, String.raw`\$&`)
  return new RegExp(`^${escaped.replaceAll('*', '.*')}$`)
}

/**
 * Track each agent independently until a user interjection or successful restart call.
 * @param config - validated tool name filters.
 * @param thresholds - sorted reminder counts.
 * @returns operations for observing results and resetting an agent's chain.
 */
export function createRepeatTracker(
  config: Required<Pick<Config, 'include' | 'exclude' | 'restartCountAfter'>>,
  thresholds: readonly number[],
): {
  observe: (exec: ToolExecution, result: Readonly<ToolExecutionResult>) => Repeat | undefined
  reset: (agent: Agent) => void
} {
  const thresholdSet = new Set(thresholds)
  const includePatterns = config.include.map(wildcardToRegExp)
  const excludePatterns = config.exclude.map(wildcardToRegExp)
  const restartPatterns = config.restartCountAfter.map(wildcardToRegExp)
  const chains = new WeakMap<Agent, Chain>()

  /** Whether a tool participates in the chain (untracked calls are transparent: they neither count nor reset). */
  function tracked(toolName: string): boolean {
    if (includePatterns.length > 0 && !includePatterns.some(pattern => pattern.test(toolName))) return false
    return !excludePatterns.some(pattern => pattern.test(toolName))
  }

  function observe(exec: ToolExecution, result: Readonly<ToolExecutionResult>): Repeat | undefined {
    if (!exec.agent || exec.parent !== undefined) return undefined
    if (!result.isError && restartPatterns.some(pattern => pattern.test(exec.name))) {
      chains.delete(exec.agent)
      return undefined
    }
    if (!tracked(exec.name)) return undefined
    const canonical = canonicalize(exec.arguments)
    const key = JSON.stringify([exec.name, canonical])
    const chain = chains.get(exec.agent)
    const count = chain !== undefined && chain.key === key ? chain.count + 1 : 1
    chains.set(exec.agent, { key, count })
    if (!thresholdSet.has(count)) return undefined
    return { toolName: exec.name, count, canonical, firstThreshold: count === thresholds[0] }
  }

  function reset(agent: Agent): void {
    chains.delete(agent)
  }

  return { observe, reset }
}
