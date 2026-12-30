/** Entries one model step declared, shared by its direct calls and program calls. @module */
import { observationContext, type ObservationContext } from '@deepseek-ai/dsh-scope'
import type { Agent } from '@deepseek-ai/dsh-agent'
import type { ToolDefinition } from './contracts.ts'
import type { ToolRegistry } from './registry.ts'
import { resolveToolList } from './entries.ts'

declare module '@deepseek-ai/dsh-agent' {
  interface PreStepInput {
    /** Same captured declarations as prompt assembly. Absent for standalone admissions. */
    readonly toolStep?: ToolStep
  }
}

/** The live subset of a captured step, before approval and execution checks. */
export interface StepTools {
  readonly direct: readonly ToolDefinition[]
  readonly catalog?: ToolDefinition['loadingCatalog']
}

/**
 * The root entries one model step declares to its model. Calls from that step
 * execute only the exact declared entries; a PTC registry also pins the
 * program bindings it declared for the step. Additions and replacements made
 * while the model responds take effect in the next step; a declared tool that
 * is removed or withdrawn for the Agent fails the step's unstarted calls as
 * `UNKNOWN_TOOL`.
 */
export class ToolStep {
  private readonly entries: ReadonlyMap<string, ToolDefinition>

  /** Capture order and viewer identity for host-side registration checks. */
  readonly observation: ObservationContext

  private constructor(readonly agent: Agent, declarations: readonly ToolDefinition[], readonly observationKey?: object) {
    this.observation = observationContext(agent, this)
    this.entries = new Map(declarations.map(definition => [definition.name, definition]))
  }

  /**
   * Capture the entries a registry offers an Agent now; `ctx.tools` answers from the Agent's selected root.
   * @param tools - registry whose entries the step declares.
   * @param agent - Agent whose model step this is.
   * @returns the captured step.
   * @throws ToolRegistryUnavailableError when `ctx.tools` has no available root for the Agent.
   * @throws ToolCompositionError when the registry offers several definitions under one name.
   */
  static capture(tools: Pick<ToolRegistry, 'getAll' | 'getDeclarations' | 'observationKey'>, agent: Agent): ToolStep {
    const declarations = tools.getDeclarations?.(agent) ?? tools.getAll(agent)
    return new ToolStep(agent, resolveToolList(declarations), tools.observationKey)
  }

  /** Declared root entries in declaration order. */
  get declarations(): readonly ToolDefinition[] {
    return [...this.entries.values()]
  }

  /**
   * Keep declared entries whose exact definitions are still offered to this Agent.
   * @param resolve - Current lookup on the root serving this call.
   * @returns Direct entries in step order, before approval and execution checks.
   */
  remaining(resolve: (name: string) => ToolDefinition | undefined): readonly ToolDefinition[] {
    return this.declarations.filter(entry => resolve(entry.name) === entry)
  }

  /**
   * Recheck the loader and its advertised definitions in the same scope as direct entries.
   * @param resolve - Current root lookup for this step's Agent.
   * @returns Live declarations and the loader's remaining exact candidates.
   */
  available(resolve: (name: string) => ToolDefinition | undefined): StepTools {
    const direct = this.remaining(resolve)
    const catalog = direct.find(tool => tool.name === 'load_tools')?.loadingCatalog
    if (!catalog) return { direct }
    const entries = catalog.entries.filter(tool => resolve(tool.name) === tool)
    return { direct, catalog: { entries, release: catalog.release } }
  }

  /**
   * Test whether this step declared one exact entry.
   * @param definition - entry resolved by a registry.
   * @returns whether the step declared this definition under its name.
   */
  declares(definition: ToolDefinition): boolean {
    return this.entries.get(definition.name) === definition
  }
}
