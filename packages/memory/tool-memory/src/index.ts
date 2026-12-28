/**
 * Function plugin providing KV-cache-safe baseline memory injection, dual-track
 * background auto-extraction, static prompt guidance, and four memory tools.
 *
 * @module @deepseek-ai/dsh-tool-memory
 */

import type { Context } from '@deepseek-ai/cordis'
import Schema from '@deepseek-ai/schemastery'
import type {} from '@deepseek-ai/dsh-agent'
import type {} from '@deepseek-ai/dsh-compaction'
import type {} from '@deepseek-ai/dsh-memory'
import type {} from '@deepseek-ai/dsh-session-projection'
import type {} from '@deepseek-ai/dsh-session-query'
import type {} from '@deepseek-ai/dsh-system-prompt'
import type {} from '@deepseek-ai/dsh-tools'
import type {} from '@deepseek-ai/dsh-working-directory'

import { registerMemoryBaseline, registerMemoryGuidance } from './input/baseline.ts'
import { MemoryAutoExtractor, type AutoExtractOptions } from './output/extractor.ts'
import { createMemoryTools } from './output/tools.ts'
import { memoryBaselineProjectionDefinition } from './projection.ts'

/** Cordis plugin name. */
export const name = 'tool-memory'

/** Services required before this plugin activates. */
export const inject = [
  'agents',
  'memory',
  'tools',
  'systemPrompt',
  'sessionProjections',
  'workingDirectory',
]

/** Optional background extraction configuration. */
export interface AutoExtractConfig {
  /** Enable background extraction on compaction and idle turn intervals (default `true`). */
  enabled?: boolean
  /** Minimum completed turns between idle-triggered extractions (default `6`). */
  everyTurns?: number
  /** Minimum transcript length before invoking the extractor model (default `800`). */
  minTranscriptChars?: number
  /** Explicit provider route override; empty reuses the session's last answered route. */
  provider?: string
  /** Explicit model id override; empty reuses the session's last answered route. */
  model?: string
  /** Max output tokens allocated to the extraction request (default `1024`). */
  maxTokens?: number
}

/** Plugin configuration for `@deepseek-ai/dsh-tool-memory`. */
export interface Config {
  /** Inject the frozen `MEMORY.md` baseline once per session and after compaction (default `true`). */
  injectBaseline?: boolean
  /** Hard upper bound on `memory_search` results (default `10`). */
  maxSearchResults?: number
  /** Background auto-extraction settings. */
  autoExtract?: AutoExtractConfig
}

/** Schemastery config schema for Loader validation. */
export const Config: Schema<Config> = Schema.object({
  injectBaseline: Schema.boolean().default(true).description('Inject frozen baseline memory once per session and after compaction.'),
  maxSearchResults: Schema.number().default(10).description('Maximum hits returned by memory_search.'),
  autoExtract: Schema.object({
    enabled: Schema.boolean().default(true),
    everyTurns: Schema.number().default(6),
    minTranscriptChars: Schema.number().default(800),
    provider: Schema.string().default(''),
    model: Schema.string().default(''),
    maxTokens: Schema.number().default(1024),
  }).default({}),
})

/** Validate a positive integer config field. */
function assertPositiveInt(label: string, value: number): number {
  if (!Number.isSafeInteger(value) || value < 1) {
    throw new TypeError(`tool-memory: ${label} must be a safe integer >= 1, got ${String(value)}`)
  }
  return value
}

/**
 * Mount the `memoryBaseline` projection, baseline injector, static prompt section,
 * four memory tools, and dual-track background extractor.
 * @param ctx - plugin context.
 * @param config - validated plugin configuration.
 */
export async function apply(ctx: Context, config: Config = {}): Promise<void> {
  const injectBaseline = config.injectBaseline ?? true
  const maxSearchResults = assertPositiveInt('maxSearchResults', config.maxSearchResults ?? 10)
  const rawAuto = config.autoExtract ?? {}
  const autoExtract: AutoExtractOptions = {
    enabled: rawAuto.enabled ?? true,
    everyTurns: assertPositiveInt('autoExtract.everyTurns', rawAuto.everyTurns ?? 6),
    minTranscriptChars: assertPositiveInt('autoExtract.minTranscriptChars', rawAuto.minTranscriptChars ?? 800),
    provider: rawAuto.provider ?? '',
    model: rawAuto.model ?? '',
    maxTokens: assertPositiveInt('autoExtract.maxTokens', rawAuto.maxTokens ?? 1024),
  }

  const projection = await ctx.sessionProjections.register(memoryBaselineProjectionDefinition)

  registerMemoryGuidance(ctx)

  let localMemoryVersion = 0
  const bumpLocalVersion = (): void => {
    localMemoryVersion += 1
  }
  const readMemoryVersion = (): number => {
    const provider = ctx.memory as { version?: number }
    return typeof provider.version === 'number' ? provider.version : /* v8 ignore next -- non-local providers omit version */ localMemoryVersion
  }

  for (const tool of createMemoryTools(ctx, maxSearchResults, bumpLocalVersion)) {
    ctx.tools.register(tool, `tool-memory:tool:${tool.name}`)
  }

  registerMemoryBaseline(ctx, projection, injectBaseline, readMemoryVersion)

  const extractor = new MemoryAutoExtractor(ctx, autoExtract, projection)
  extractor.mount()
}
