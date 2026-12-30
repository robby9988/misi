/** Shared inputs and evidence for isolated context experiments. */
import type { GenerateOptions, StreamChunk } from '@deepseek-ai/dsh-llm'

/** Independent fixture families for tuning and confirmation. */
export type Sample = 'development' | 'holdout'
/** Combinations of read queries (B/D) and automatic previews (C/D). */
export type Variant = 'A' | 'B' | 'C' | 'D'
/** Independent context control exposure. Omitted cells retain the original allowlist. */
export type Management = 'available' | 'prompted'
/** Scripted strategies for following IDs encountered while reading a preview. */
export const lookupModes = ['exact', 'grouped', 'paired', 'capacity'] as const
/** One search strategy for a complete comparison run. */
export type Lookup = typeof lookupModes[number]

/** One model request in a zero-based user turn. */
export interface DecisionInput {
  phase: number
  request: GenerateOptions
  signal: AbortSignal
}

/** Model output, including terminal chunks, from only the supplied request. */
export type Decide = (input: DecisionInput) => Promise<StreamChunk[]> | StreamChunk[]

/** Result of independent checks. Reasons identify failures without quoting task data. */
export interface Grade {
  pass: boolean
  reasons: string[]
}

/** Synthetic task. Only prompts and current files are exposed to the Agent. */
export interface Scenario {
  work?: WorkFixture
  skills?: { name: string; description: string; body: string }[]
  id: string
  title: string
  prompts: string[]
  files: string[]
  skip?: string
  scripted: (input: DecisionInput & { variant: Variant }) => Promise<StreamChunk[]> | StreamChunk[]
  grade: (observation: Observation) => Grade
}

/** Host observations retained for offline rescoring. */
export interface Observation {
  work?: WorkEvidence | undefined
  skillEvidence?: { initialText: string; declared: boolean; calls: string[] } | undefined
  answers: string[]
  changes: string[]
  requests: number
  inputTokens: number | null
  outputTokens: number | null
  tools: { name: string; seq: number; error: boolean; phase?: number | undefined; text?: string | undefined }[]
  sessionId: string
}

/** Bounded project on disk. Checks receive file contents only, never executable user code. */
export interface WorkFixture {
  initial: Record<string, string>
  writable: string[]
  check: (files: Record<string, string>) => boolean
}

/** Actual arguments and completion order in a synthetic workspace. */
export interface WorkAction {
  callId?: string | undefined
  name: string
  args: string
  phase: number
  error: boolean
  seq: number
}

/** File snapshots after each user turn, plus direct tool results from the Session. */
export interface WorkEvidence {
  snapshots: Record<string, string>[]
  actions: WorkAction[]
  resumed: boolean
  overlap: boolean
  runningAtWrite?: boolean | undefined
}

/** One isolated execution with bounded model requests. */
export interface HostInput {
  management?: Management | undefined
  scenario: Scenario
  variant: Variant
  signal: AbortSignal
  decide: Decide
}

/** Explicit online run settings. Prices are currency units per million tokens. */
export interface LiveOptions {
  endpoint: string
  model: string
  apiKey: string
  budget: number
  inputPrice: number
  outputPrice: number
  maxInputTokens: number
  maxOutputTokens: number
  fetch?: typeof fetch
}

/** Accumulated usage, with null for unresolved charges. */
export interface LiveUsage {
  cacheReadTokens?: number | null
  inputTokens: number | null
  outputTokens: number | null
  cost: number | null
}

/** Finalized experiment result. Missing observations must not be scored as passes. */
export interface RunRow {
  management?: Management | undefined
  cacheReadTokens?: number | null | undefined
  attempts?: {
    phase: number
    startMs: number
    elapsedMs: number
    toolTextBytes: number
    requestBytes?: number | undefined
    declared?: string[] | undefined
    loadable?: string[] | undefined
    changedToolMessages?: number | undefined
    priorReadVisible?: boolean | undefined
    servedModel?: string | undefined
    inputTokens: number | null
    outputTokens: number | null
  }[] | undefined
  runId: string
  caseId: string
  variant: Variant
  sample: Sample
  seed: number
  mode: 'scripted' | 'live'
  status: 'passed' | 'failed' | 'skipped' | 'timeout' | 'budget' | 'error'
  elapsedMs: number
  cost: number | null
  reasons: string[]
  observation: Observation | null
}
