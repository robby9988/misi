/** Definition identities and typed relations in one source revision of the harness. */

/** Plugin effects which participate in a task without exposing a tool. */
export type ParticipationKind = 'context' | 'policy' | 'feedback' | 'driver'
const participationKinds: readonly ParticipationKind[] = ['context', 'policy', 'feedback', 'driver']

type Kind = ParticipationKind | 'package' | 'protocol' | 'service' | 'provider' | 'tool' | 'skill' | 'model-use' | 'composite' | 'exposure' | 'factory' | 'projection' | 'command'
type Relation = 'references' | 'imports' | 'feeds' | 'observes' | 'owns' | 'provides' | 'requires' | 'contains' | 'activates' | 'exposes' | 'selects' | 'uses'

/** Package-qualified logical identity. Release, runtime registration and call identities are separate. */
export type ContributionId = `${string}:${Kind}:${string}`

/** Role in one composition. Only explicitly exported members form its public operations. */
export interface ContributionMember {
  readonly role: string
  readonly mode: 'required' | 'optional' | 'conditional' | 'select'
  readonly operation?: string
  readonly result?: string
  /** Fixed argument values identifying the operation within a multi-action tool. */
  readonly arguments?: Readonly<Record<string, string | boolean>>
  /** The plugin chooses this direct tool's name at registration. */
  readonly registeredName?: true
}

/** Descriptive facets. Empty lists mean that no claim is available from the catalog. */
export interface ContributionFacets {
  readonly domain: string
  readonly roles: readonly string[]
  readonly flow: readonly ('input' | 'inference' | 'output' | 'feedback')[]
  readonly scope: 'agent' | 'service' | 'preset' | 'registration' | 'unspecified'
  readonly phases: readonly ('mount' | 'activation' | 'step' | 'call' | 'background')[]
  readonly resources: readonly string[]
}

/** Static definition metadata. Source paths are evidence and can change independently of the key. */
export interface Contribution {
  readonly owner: string
  readonly kind: Kind
  readonly key: string
  readonly packageVersion: string
  readonly description: string
  readonly source: string
  readonly facets?: ContributionFacets
  readonly participation?: {
    readonly surface: 'agent' | 'tools'
    readonly events: readonly string[]
    readonly delivery: 'current-step' | 'current-call' | 'next-step' | 'next-turn'
  }
}

/** One directed dependency or composition fact, with the condition under which it applies. */
export interface ContributionLink {
  readonly from: ContributionId
  readonly relation: Relation
  readonly to: ContributionId
  readonly condition?: string
  /** Explicit observation key for a condition that can be evaluated independently of the target. */
  readonly gate?: string
  readonly member?: ContributionMember
  readonly phase?: 'mount' | 'activation' | 'step' | 'call' | 'background'
  readonly feature?: string
  /** Restrict a composite's service requirement to one exported operation. */
  readonly forOperation?: string
  /** A concrete route and registration may be checked for this model operation. */
  readonly binding?: 'adapter'
  /** Named static imports, grouped by module and import mode. */
  readonly usage?: { readonly source: string; readonly names: readonly string[] }
  readonly publicName?: string
  readonly providerName?: string
}

const endpoints: Record<Relation, readonly [readonly Kind[], readonly Kind[]]> = {
  feeds: [['feedback'], ['context']],
  observes: [['feedback'], ['tool']],
  owns: [['package'], [...participationKinds, 'protocol', 'service', 'provider', 'tool', 'skill', 'model-use', 'composite', 'exposure', 'factory', 'command', 'projection']],
  references: [['package'], ['package', 'protocol']],
  imports: [['package'], ['protocol']],
  provides: [['provider'], ['service']],
  requires: [[...participationKinds, 'package', 'model-use', 'factory', 'tool', 'composite', 'command', 'projection'], ['service']],
  contains: [['composite'], [...participationKinds, 'composite', 'provider', 'service', 'tool', 'factory', 'model-use', 'skill', 'projection', 'command', 'exposure']],
  activates: [['skill', 'tool'], ['tool']],
  exposes: [['exposure'], ['tool']],
  selects: [['exposure'], ['provider']],
  uses: [[...participationKinds, 'package', 'tool', 'skill', 'composite', 'projection', 'command'], ['service']],
}

/**
 * Build a deterministic definition graph. Resolve forward references after catalog collection.
 * @param definitions - contributions in a single repository snapshot.
 * @param links - typed facts between definitions.
 * @returns stable definitions and links sorted by identity.
 * @throws for ambiguous identities, malformed edges or recursive containment.
 */
export function contributionGraph(definitions: readonly Contribution[], links: readonly ContributionLink[]) {
  const nodes = new Map<ContributionId, Contribution>()
  for (const item of definitions) {
    const { owner, kind, key } = item
    const id: ContributionId = `${owner}:${kind}:${key}`
    if (!owner || owner.includes(':') || !key.trim() || !item.packageVersion || !item.description.trim() || !item.source) {
      throw new Error(`Incomplete contribution: ${id}`)
    }
    if (participationKinds.some(value => value === kind) !== !!item.participation
      || (item.participation && !item.participation.events.length)) throw new Error(`Invalid participation: ${id}`)
    if (nodes.has(id)) throw new Error(`Duplicate contribution: ${id}`)
    nodes.set(id, item)
  }

  const edges = new Map<string, ContributionLink>()
  const children = new Map<ContributionId, ContributionId[]>()
  const roles = new Map<string, ContributionMember>()
  const operations = new Map<string, string>()
  for (const link of links) {
    const { from, relation, to } = link
    const parent = nodes.get(from)
    const child = nodes.get(to)
    if (!parent || !child) throw new Error(`Missing contribution: ${!parent ? from : to}`)
    const [sources, targets] = endpoints[relation]
    const edge = JSON.stringify([from, relation, to, link.member?.role, link.phase, link.feature, link.usage?.source, link.forOperation])
    if (!sources.includes(parent.kind) || !targets.includes(child.kind)) throw new Error(`Invalid relation: ${edge}`)
    if (relation === 'owns' && parent.owner !== child.owner) throw new Error(`Wrong owner: ${edge}`)
    const sourceLink = relation === 'imports' || relation === 'references'
    if (sourceLink !== !!link.usage || (link.usage && (!link.usage.source.trim() || !link.usage.names.length))) {
      throw new Error(`Invalid import evidence: ${edge}`)
    }
    if (link.binding && (relation !== 'requires' || to !== 'llm:service:llm' || link.phase !== 'call'
      || (parent.kind !== 'model-use' && from !== 'llm:composite:inference'))) {
      throw new Error(`Invalid adapter binding: ${edge}`)
    }
    if (link.gate !== undefined && (relation !== 'contains' || !link.condition?.trim() || !link.gate.trim())) {
      throw new Error(`Invalid condition key: ${edge}`)
    }
    if (link.member) {
      const { role, mode, operation, result } = link.member
      if (relation !== 'contains' || !role.trim() || (mode === 'conditional' && !link.condition?.trim())) {
        throw new Error(`Invalid composition member: ${edge}`)
      }
      if (link.member.registeredName && child.kind !== 'tool') throw new Error(`Expected a named tool: ${edge}`)
      if (link.member.arguments && (child.kind !== 'tool' || !operation || !Object.keys(link.member.arguments).length)) {
        throw new Error(`Invalid operation arguments: ${edge}`)
      }
      if (operation !== undefined || result !== undefined) {
        if (!operation?.trim() || !result?.trim()) throw new Error(`Incomplete operation: ${edge}`)
        const key = JSON.stringify([from, operation])
        if (operations.has(key) && operations.get(key) !== role) throw new Error(`Ambiguous operation: ${edge}`)
        operations.set(key, role)
      }
      const key = JSON.stringify([from, role])
      const previous = roles.get(key)
      if (previous && (mode !== 'select' || previous.mode !== mode || previous.operation !== operation || previous.result !== result)) {
        throw new Error(`Conflicting role: ${edge}`)
      }
      roles.set(key, link.member)
    }
    if ((link.publicName !== undefined || link.providerName !== undefined)
      && (relation !== 'exposes' || !link.publicName?.trim() || link.providerName?.trim() === '')) {
      throw new Error(`Invalid exposure: ${edge}`)
    }
    if (link.feature !== undefined && (relation !== 'requires' || !link.feature.trim() || !link.phase)) {
      throw new Error(`Invalid feature requirement: ${edge}`)
    }
    if (edges.has(edge)) throw new Error(`Duplicate relation: ${edge}`)
    edges.set(edge, link)
    if (relation === 'contains') {
      const members = children.get(from) ?? []
      members.push(to)
      children.set(from, members)
    }
  }

  for (const link of links) {
    if (link.forOperation === undefined) continue
    if (link.relation !== 'requires' || !link.phase || link.phase === 'mount'
      || !operations.has(JSON.stringify([link.from, link.forOperation]))) {
      throw new Error(`Invalid operation requirement: ${link.from} / ${link.forOperation}`)
    }
  }
  const done = new Set<ContributionId>()
  const path = new Set<ContributionId>()
  function visit(id: ContributionId): void {
    if (done.has(id)) return
    if (path.has(id)) throw new Error(`Recursive composition: ${[...path, id].join(' -> ')}`)
    path.add(id)
    for (const child of children.get(id) ?? []) visit(child)
    path.delete(id)
    done.add(id)
  }
  for (const [id, item] of nodes) {
    if (item.kind !== 'composite') continue
    if (!children.has(id)) throw new Error(`Empty composition: ${id}`)
    visit(id)
  }

  function compare([a]: [string, unknown], [b]: [string, unknown]): number {
    if (a === b) return 0
    return a < b ? -1 : 1
  }
  const relations = [...edges].sort(compare).map(([, link]) => link)
  return {
    definitions: [...nodes].sort(compare).map(([id, item]) => ({ id, ...item })),
    relations,
    paths: provisionPaths(relations),
  }
}

/**
 * Find direct consumers and the specific provision paths that require a service.
 * @param graph - validated catalog for this revision.
 * @param id - service or protocol definition ID.
 * @returns direct references and affected branches, including their activation conditions.
 */
export function dependencyImpact(graph: ReturnType<typeof contributionGraph>, id: string) {
  const target = graph.definitions.find(item => item.id === id)
  if (!target || (target.kind !== 'service' && target.kind !== 'protocol')) {
    throw new Error(`Expected a service or protocol ID: ${id}`)
  }
  const incoming = graph.relations.filter(edge => edge.to === id)
  return {
    target: target.id,
    references: incoming.filter(edge => edge.relation === 'references' || edge.relation === 'imports'),
    uses: incoming.filter(edge => edge.relation === 'uses'),
    requirements: incoming.filter(edge => edge.relation === 'requires'),
    paths: graph.paths.filter(path => path.requirements.some(edge => edge.to === id)),
  }
}

/** Follow structural edges only. Each path retains its own roles, conditions and operation checks. */
function provisionPaths(links: readonly ContributionLink[]) {
  const outgoing = Map.groupBy(links, link => link.from)
  const paths: {
    origin: ContributionId
    target: ContributionId
    steps: readonly ContributionLink[]
    requirements: readonly ContributionLink[]
    activations: readonly ContributionLink[]
    interactions?: readonly ContributionLink[]
  }[] = []
  const activations = Map.groupBy(links.filter(link => link.relation === 'activates'), link => link.to)
  function expand(origin: ContributionId, current: ContributionId, steps: ContributionLink[]): void {
    const next = outgoing.get(current)?.filter(link => ['contains', 'exposes', 'selects'].includes(link.relation)) ?? []
    if (next.length) {
      for (const link of next) expand(origin, link.to, [...steps, link])
      return
    }
    const ids = [origin, ...steps.map(step => step.to)]
    const interactions = outgoing.get(current)?.filter(link => link.relation === 'observes' || link.relation === 'feeds')
    paths.push({
      ...interactions?.length ? { interactions } : {},
      origin, target: current, steps,
      requirements: ids.flatMap((id, index) => outgoing.get(id)?.filter(link => link.relation === 'requires'
        && (!link.forOperation || link.forOperation === steps[index]?.member?.operation)) ?? []),
      activations: activations.get(current) ?? [],
    })
  }
  for (const [id, edges] of outgoing) {
    if (edges.some(link => link.relation === 'contains' || link.relation === 'exposes')) expand(id, id, [])
    for (const link of edges) {
      if (link.relation === 'provides') expand(id, link.to, [link])
    }
  }
  return paths
}
