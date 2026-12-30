/**
 * Compose the durable skill catalog, user gestures and model-facing loader.
 * All three resolve against the active agent's skill registry.
 *
 * @module @deepseek-ai/dsh-tool-skill
 */

import type {} from '@deepseek-ai/dsh-working-directory'
import type { Context } from '@deepseek-ai/cordis'
import z from '@deepseek-ai/schemastery'
import { isSkillName } from '@deepseek-ai/dsh-skill'
import { registerSkillCatalog, skillDirectory } from './input/catalog.ts'
import { registerSkillInvocations } from './input/invocation.ts'
import { registerSkillTool } from './output/skill.ts'

/** Cordis plugin name. */
export const name = 'tool-skill'

/** Services shared by scoped discovery and skill execution. */
export const inject = ['agents', 'tools', 'skills', 'workingDirectory']

const DEFAULT_CATALOG_DESCRIPTION_MAX_LENGTH = 500

function assertPositiveInteger(name: string, value: number, minimum = 1): void {
  if (!Number.isInteger(value) || value < minimum) {
    throw new Error(`tool-skill: ${name} must be an integer greater than or equal to ${minimum}`)
  }
}

/**
 * Durable provider and item records for one published session skill catalog. The catalog is a
 * `catalog`-form context, so it records the entries it published beside the
 * model-facing prose: a consumer presenting the list must not re-parse the
 * `<available_skills>` block, whose framing exists for the model.
 */
export interface SkillCatalogSource {
  readonly kind: 'skill-catalog'
  readonly form: 'catalog'
  /** Marks a replacement catalog rather than this session's first publication. */
  readonly update?: true
  /** Some discovery failed; entries contain only skills found in this observation. Absence means complete. */
  readonly incomplete?: true
  /** Exactly the entries this message published, in catalog order. */
  readonly entries: readonly { readonly name: string; readonly description: string }[]
}

declare module '@deepseek-ai/dsh-llm' {
  interface MessageSourceMap {
    'skill-catalog': SkillCatalogSource
  }
}

/** Model-facing skill catalog configuration. */
export interface Config {
  /** Maximum normalized description length rendered in the session catalog; minimum 3. */
  catalogDescriptionMaxLength?: number
  /** Shared UTF-16 allowance for normalized descriptions, with a minimum of three per skill. */
  catalogDescriptionBudget?: number
  /** Exact skill names omitted from this tool's catalog, named loads and user invocations. */
  excludedSkills?: string[]
}

/** Validate and default the model-facing skill catalog configuration. */
export const Config: z<Config> = z.object({
  catalogDescriptionMaxLength: z.number().default(DEFAULT_CATALOG_DESCRIPTION_MAX_LENGTH),
  catalogDescriptionBudget: z.number(),
  excludedSkills: z.array(z.string()).default([]),
})

/**
 * Mount the loader and both sources of skill context with one exclusion list.
 * @param ctx - plugin context owning all three registrations.
 * @param config - catalog limits and excluded names.
 */
export function apply(ctx: Context, config: Config = {}): void {
  const catalogDescriptionMaxLength = config.catalogDescriptionMaxLength ?? DEFAULT_CATALOG_DESCRIPTION_MAX_LENGTH
  assertPositiveInteger('catalogDescriptionMaxLength', catalogDescriptionMaxLength, 3)

  const excludedSkills = new Set(config.excludedSkills)
  for (const name of excludedSkills) {
    if (!isSkillName(name)) throw new RangeError(`invalid excluded skill name "${name}"`)
  }

  if (config.catalogDescriptionBudget !== undefined) assertPositiveInteger('catalogDescriptionBudget', config.catalogDescriptionBudget, 3)
  const discover = skillDirectory(ctx, excludedSkills)
  registerSkillTool(ctx, excludedSkills, discover)
  // Both listeners await next(), so the catalog enters the request before the invoked bodies.
  registerSkillInvocations(ctx, excludedSkills)
  registerSkillCatalog(ctx, discover, catalogDescriptionMaxLength, config.catalogDescriptionBudget)
}
