/** Read-only composition checks against explicit observations from one viewer and step. */
import { z } from 'zod'
import type { ContributionId, ContributionLink, contributionGraph } from './contribution-model.ts'

type Graph = ReturnType<typeof contributionGraph>
type Status = 'ready' | 'blocked' | 'unknown'

const observationSchema = z.object({
  viewerId: z.number().int().nullable(),
  stepId: z.number().int().nullable(),
  observationId: z.string().min(1),
})
const registrationSchema = z.object({
  instanceId: z.number().int(), registryId: z.number().int().optional(), state: z.enum(['active', 'disposed']),
})
const evidenceSchema = z.strictObject({
  adapters: z.strictObject({
    observation: observationSchema,
    entries: z.array(z.object({
      definitionId: z.string().optional(),
      routes: z.array(z.string().min(1)),
      registration: registrationSchema.extend({ registryId: z.number().int() }),
    })),
    bindings: z.record(z.string(), z.strictObject({
      registryId: z.number().int(), instanceId: z.number().int(), route: z.string().min(1),
    })).optional(),
  }).optional(),
  participation: z.object({
    observation: observationSchema,
    entries: z.array(z.object({
      definitionId: z.string(),
      surface: z.enum(['agent', 'tools']),
      registration: registrationSchema.extend({ fiberId: z.number().int(), registryId: z.number().int() }),
    })),
  }).optional(),
  facts: z.record(z.string(), z.boolean()).optional(),
  toolPaths: z.array(z.object({
    name: z.string(),
    definitionId: z.string().optional(),
    providerName: z.string().optional(),
    pendingProgram: z.boolean().optional(),
    observation: observationSchema.optional(),
    via: z.array(z.string()),
    visibility: z.enum(['visible', 'restricted', 'shadowed', 'conflict']),
    registration: registrationSchema,
    declared: z.boolean().optional(),
    programs: z.array(z.string()),
  })).optional(),
})

type Evidence = z.infer<typeof evidenceSchema>

/** One logical group or fact with enough detail to reproduce the decision. */
interface Decision {
  readonly label: string
  readonly status: Status
  readonly rule: 'all' | 'any' | 'fact'
  readonly detail?: string
  readonly children: readonly Decision[]
  readonly optional?: readonly Decision[]
}

/** A required operation and its optional siblings are evaluated independently. */
interface Resolution {
  readonly composition: ContributionId
  readonly status: Status
  readonly required: readonly Decision[]
  readonly preferred: readonly Decision[]
}

/**
 * Decode service facts, scoped tools, plugin effects and model adapter observations.
 * @param text - JSON from one host observation or a proposed scenario.
 * @returns checked evidence. Omitted keys remain unknown.
 */
export function parseEvidence(text: string): Evidence {
  return evidenceSchema.parse(JSON.parse(text.replace(/^\uFEFF/u, '')))
}

function group(label: string, rule: 'all' | 'any', children: Decision[]): Decision {
  const decisive = rule === 'all' ? 'blocked' : 'ready'
  const fallback = rule === 'all' ? 'ready' : 'blocked'
  let status: Status = fallback
  if (!children.length || children.some(child => child.status === 'unknown')) status = 'unknown'
  if (children.some(child => child.status === decisive)) status = decisive
  return { label, rule, status, children }
}

function check(label: string, value: boolean | undefined, detail: string): Decision {
  return { label, rule: 'fact', status: value === undefined ? 'unknown' : value ? 'ready' : 'blocked', detail, children: [] }
}

function toolEvidence(id: ContributionId, paths: NonNullable<Evidence['toolPaths']>, name: string | undefined, provider?: string): Decision {
  const offers = paths.map((path) => {
    const route = [path.name, ...path.via].join(' / ')
    const label = `#${path.registration.instanceId} ${route}`
    if (path.registration.state === 'disposed') return check(label, false, 'disposed')
    if (path.visibility !== 'visible') return check(label, false, path.visibility)
    if (name !== undefined && path.name !== name) return check(label, false, `expected entry: ${name}`)
    if (provider && path.providerName !== provider) {
      return check(label, path.providerName === undefined ? undefined : false, `expected provider: ${provider}`)
    }
    const stepId = path.observation?.stepId
    if (path.declared && stepId != null && path.registration.instanceId > stepId) {
      return check(label, false, 'registered after step capture')
    }
    if (path.declared) return check(label, true, 'declared')
    if (path.programs.length) return check(label, true, `program: ${path.programs.join(', ')}`)
    if (path.pendingProgram) return check(label, undefined, 'program bindings pending')
    return check(label, path.declared, path.declared === undefined ? 'step unknown' : 'outside captured declarations')
  })
  return group(id, 'any', offers)
}

/** Test prospective dispatch against one complete adapter registry snapshot. */
function adapterDecision(consumer: ContributionId, adapters: NonNullable<Evidence['adapters']>, provider?: ContributionId): Decision {
  const binding = adapters.bindings?.[consumer]
  const label = provider ?? `${consumer} adapter`
  if (binding) {
    const key = `${binding.route} · registry #${binding.registryId} · instance #${binding.instanceId}`
    const entry = adapters.entries.find(row => row.registration.registryId === binding.registryId
      && row.registration.instanceId === binding.instanceId)
    if (!entry) return check(label, false, `${key} · absent`)
    if (entry.registration.state !== 'active') return check(label, false, `${key} · disposed`)
    if (!entry.routes.includes(binding.route)) return check(label, false, `${key} · route withdrawn`)
    if (provider && !entry.definitionId) return check(label, undefined, `${key} · unidentified provider`)
    return check(label, !provider || provider === entry.definitionId, key)
  }
  const active = adapters.entries.filter(row => row.registration.state === 'active' && row.routes.length)
  if (!active.length) return check(label, false, 'no active routes')
  if (!provider) return check(label, undefined, 'adapter binding unknown')
  const matches = active.filter(row => row.definitionId === provider)
  if (matches.length) return check(label, true, matches.map(row => `#${row.registration.instanceId} ${row.routes.join(', ')}`).join(' / '))
  return check(label, active.some(row => !row.definitionId) ? undefined : false, 'no identified registration')
}

/**
 * Resolve public operations or the complete role tree without invoking providers.
 * @param graph - validated source graph.
 * @param query - exact ID or unique key of a composite, model use or participation.
 * @param request - mandatory and preferred operations with observations for this evaluation.
 * @returns three-valued decisions and all alternatives, including unsuccessful candidates.
 */
export function resolveComposition(graph: Graph, query: string, request: {
  required?: readonly string[]
  preferred?: readonly string[]
  evidence?: Evidence
} = {}): Resolution {
  const matches = graph.definitions.filter(item => (item.kind === 'composite' || item.kind === 'model-use' || item.participation)
    && (item.id === query || item.key === query))
  const [root] = matches
  if (!root || matches.length !== 1) throw new Error(`Expected one composite, model use or participation for "${query}", found ${matches.length}`)
  const outgoing = Map.groupBy(graph.relations, edge => edge.from)
  const facts = new Map(Object.entries(request.evidence?.facts ?? {}))
  const rows = request.evidence?.toolPaths ?? []
  const contexts = new Set(rows.map(row => JSON.stringify([row.registration.registryId, row.observation])))
  if (contexts.size > 1) throw new Error('Mixed tool observations: use a single registry, viewer and step')
  const paths = Map.groupBy(rows, path => path.definitionId)
  const keys = new Set<string>(graph.definitions
    .filter(item => item.kind !== 'composite' && item.kind !== 'package' && item.kind !== 'protocol')
    .map(item => item.id))
  for (const edge of graph.relations) {
    if (edge.gate) keys.add(edge.gate)
    if (edge.feature) keys.add(`${edge.to}.${edge.feature}`)
  }
  for (const key of facts.keys()) {
    if (!keys.has(key)) throw new Error(`Unknown contribution fact: ${key}`)
  }
  const definitions = new Map(graph.definitions.map(item => [item.id, item]))
  for (const item of graph.definitions) {
    if (item.kind === 'tool' && paths.has(item.id) && facts.has(item.id)) {
      throw new Error(`Conflicting tool evidence for ${item.id}`)
    }
  }
  const participation = request.evidence?.participation
  const adapters = request.evidence?.adapters
  if (adapters) {
    const batch = JSON.stringify(adapters.observation)
    if (rows.some(row => JSON.stringify(row.observation) !== batch)
      || (participation && JSON.stringify(participation.observation) !== batch)
      || new Set(adapters.entries.map(row => row.registration.registryId)).size > 1) {
      throw new Error('Mixed adapter observations: use one registry and inspection batch')
    }
    const instances = new Set<number>()
    const routes = new Set<string>()
    for (const row of adapters.entries) {
      if (instances.has(row.registration.instanceId)) throw new Error('Duplicate adapter instance')
      instances.add(row.registration.instanceId)
      if (row.registration.state !== 'active') continue
      for (const route of row.routes) {
        if (routes.has(route)) throw new Error(`Duplicate active adapter route: ${route}`)
        routes.add(route)
      }
    }
    const consumers = new Set<string>(graph.relations.filter(edge => edge.binding).map(edge => edge.from))
    for (const key of Object.keys(adapters.bindings ?? {})) {
      if (!consumers.has(key)) throw new Error(`Unknown adapter binding consumer: ${key}`)
    }
    for (const item of graph.definitions) {
      if (item.kind === 'provider' && item.key === 'llm' && facts.has(item.id)) {
        throw new Error(`Conflicting adapter evidence for ${item.id}`)
      }
    }
  }
  const effects = Map.groupBy(participation?.entries ?? [], entry => entry.definitionId)
  if (participation) {
    if (rows.some(row => JSON.stringify(row.observation) !== JSON.stringify(participation.observation))
      || new Set(participation.entries.map(entry => entry.registration.registryId)).size > 1) {
      throw new Error('Mixed participation observations: use one host and inspection batch')
    }
    for (const item of graph.definitions) {
      if (!item.participation) continue
      if (facts.has(item.id)) throw new Error(`Conflicting participation evidence for ${item.id}`)
      const entries = effects.get(item.id) ?? []
      if (entries.some(entry => entry.surface !== item.participation?.surface)) {
        throw new Error(`Unexpected participation surface for ${item.id}`)
      }
      facts.set(item.id, entries.some(entry => entry.registration.state === 'active'))
    }
  }
  const preferred = new Set(request.preferred)
  const required = new Set(request.required)
  const filtered = required.size > 0
  const available = new Set<string>()

  function installed(id: ContributionId): Decision {
    const item = definitions.get(id)
    const effect = item?.participation
    if (!effect) return check(id, facts.get(id), 'availability')
    const instances = effects.get(id)?.filter(row => row.registration.state === 'active') ?? []
    const source = instances.map(row => `#${row.registration.instanceId}`).join(', ')
    return check(id, facts.get(id), [effect.events.join(', '), effect.delivery, source].filter(Boolean).join(' → '))
  }

  function leaf(edge: ContributionLink): Decision {
    const id = edge.to
    const offers = paths.get(id)
    const definition = definitions.get(id)
    if (adapters && definition?.kind === 'provider' && definition.key === 'llm') {
      return adapterDecision(edge.from, adapters, id)
    }
    if (offers && definition?.kind === 'tool') {
      const name = edge.member?.registeredName ? undefined : edge.publicName ?? definition.key
      return toolEvidence(id, offers, name, edge.providerName)
    }
    return installed(id)
  }

  function requirements(edges: readonly ContributionLink[], operation?: string): Decision[] {
    const checks: Decision[] = []
    for (const edge of edges) {
      if (edge.forOperation !== operation) continue
      if (edge.relation === 'feeds') {
        checks.push(installed(edge.to))
        if (participation) {
          const receivers = new Set(effects.get(edge.to)?.filter(row => row.registration.state === 'active')
            .map(row => row.registration.fiberId))
          const connected = effects.get(edge.from)?.some(row =>
            row.registration.state === 'active' && receivers.has(row.registration.fiberId))
          checks.push(check(edge.to, connected ?? false, 'same plugin installation'))
        }
      }
      if (edge.relation !== 'requires') continue
      const phase = edge.binding ? `${edge.phase} · adapter` : edge.phase ?? 'dependency'
      if (!checks.some(row => row.label === edge.to && row.detail === phase)) {
        checks.push(check(edge.to, facts.get(edge.to), phase))
      }
      if (adapters && edge.binding && definitions.get(edge.from)?.kind === 'model-use') {
        checks.push(adapterDecision(edge.from, adapters))
      }
      if (edge.feature) {
        const feature = `${edge.to}.${edge.feature}`
        checks.push(check(feature, facts.get(feature), phase))
      }
    }
    return checks
  }

  function target(edge: ContributionLink): Decision {
    const checks: Decision[] = []
    const optional: Decision[] = []
    if (edge.condition) {
      if (!edge.gate) throw new Error(`Missing observation key for ${edge.from} → ${edge.to}`)
      const key = edge.gate
      checks.push(check(key, facts.get(key), edge.condition))
      if (facts.get(key) === false) return group(edge.to, 'all', checks)
    }
    if (edge.member?.operation) {
      checks.push(...requirements(outgoing.get(edge.from) ?? [], edge.member.operation))
    }
    const edges = outgoing.get(edge.to) ?? []
    const kind = definitions.get(edge.to)?.kind
    if (kind === 'composite') {
      checks.push(...members(edge.to, false, optional))
    } else if (kind === 'exposure') {
      for (const link of edges) {
        if (link.relation === 'exposes' || link.relation === 'selects') checks.push(target(link))
      }
      checks.push(leaf(edge))
    } else {
      const decision = leaf(edge)
      const args = edge.member?.arguments
      checks.push(args ? { ...decision, detail: `operation arguments: ${JSON.stringify(args)}` } : decision)
    }
    checks.push(...requirements(edges))
    if (checks.length === 1 && checks[0]?.label === edge.to && !optional.length) return checks[0]
    const decision = group(edge.to, 'all', checks)
    return optional.length ? { ...decision, optional } : decision
  }

  function members(id: ContributionId, top: boolean, optional: Decision[]): Decision[] {
    const edges = (outgoing.get(id) ?? []).filter(edge => edge.relation === 'contains')
    const roles = Map.groupBy(edges, edge => edge.member?.role ?? edge.to)
    const mandatory: Decision[] = []
    for (const [role, alternatives] of roles) {
      const member = alternatives[0]?.member
      const operation = member?.operation
      if (top && operation) {
        available.add(operation)
        if (filtered && !required.has(operation) && !preferred.has(operation)) continue
      }
      const label = operation && member.result ? `${operation} → ${member.result}` : role
      const decision = group(label, member?.mode === 'select' ? 'any' : 'all', alternatives.map(target))
      const requested = top && operation && required.has(operation)
      const preference = top && operation && preferred.has(operation)
      const internalCondition = !operation && member?.mode === 'conditional'
      if (!requested && (preference || member?.mode === 'optional' || internalCondition)) optional.push(decision)
      else mandatory.push(decision)
    }
    return mandatory
  }

  const optional: Decision[] = []
  if (!filtered && preferred.size) throw new Error('Preferred operations require at least one required operation')
  const checks = [...requirements(outgoing.get(root.id) ?? []), ...members(root.id, true, optional)]
  if (root.participation || root.kind === 'model-use') checks.unshift(installed(root.id))
  for (const name of [...required, ...preferred]) {
    if (!available.has(name)) throw new Error(`Unknown operation "${name}" for ${root.id}: ${[...available].join(', ')}`)
    if (required.has(name) && preferred.has(name)) throw new Error(`Operation is both required and preferred: ${name}`)
  }
  return { composition: root.id, status: group(root.id, 'all', checks).status, required: checks, preferred: optional }
}

/**
 * Print a decision tree, preserving the difference between mandatory and advisory checks.
 * @param report - composition decision.
 * @returns one line per check.
 */
export function renderResolution(report: Resolution): string {
  const lines = [`${report.composition}  [${report.status}]`]
  function append(node: Decision, indent: string): void {
    const note = node.rule === 'any' ? ' (any)' : ''
    const detail = node.detail ? ` · ${node.detail}` : ''
    lines.push(`${indent}[${node.status}] ${node.label}${note}${detail}`)
    for (const child of node.children) append(child, indent + '  ')
    if (node.optional?.length) {
      lines.push(indent + '  Optional')
      for (const child of node.optional) append(child, indent + '    ')
    }
  }
  for (const node of report.required) append(node, '  ')
  if (report.preferred.length) lines.push('Optional')
  for (const node of report.preferred) append(node, '  ')
  return lines.join('\n')
}
