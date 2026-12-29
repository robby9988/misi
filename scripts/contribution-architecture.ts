/** Source and composition invariants for the workspace contribution catalog. */
import { globSync, readFileSync } from 'node:fs'
import { posix, resolve } from 'node:path'
import ts from 'typescript'
import type { contributionGraph } from './contribution-model.ts'
import { collectSourceFileUses } from './source-parse-uses.ts'
import { checkParticipants, participants } from './contribution-participation.ts'

type Graph = ReturnType<typeof contributionGraph>
const prefix = '@deepseek-ai/dsh-'
const llm = prefix + 'llm'
const session = prefix + 'session'

const helpers = new Map([
  [llm, new Set(['createMessage', 'createDeveloperMessage', 'createUserMessage', 'createAssistantMessage',
    'createSystemMessage', 'createToolResultMessage', 'freezeMessage', 'boundContextSummary',
    'CONTEXT_SUMMARY_MAX_CHARS', 'callConfigEquals'])],
  [session, new Set(['SessionSeq', 'SessionLogOffset', 'SessionId', 'SESSION_FORMAT_VERSION'])],
])

/** Find the runtime names supplied by one root, including aliased re-exports. */
function rootNames(source: ts.SourceFile, root: string): string[] {
  const names: string[] = []
  for (const node of source.statements) {
    if (!ts.isImportDeclaration(node) && !ts.isExportDeclaration(node)) continue
    if (!node.moduleSpecifier || !ts.isStringLiteral(node.moduleSpecifier) || node.moduleSpecifier.text !== root) continue
    if (ts.isImportDeclaration(node)) {
      if (node.importClause?.phaseModifier === ts.SyntaxKind.TypeKeyword) continue
      if (node.importClause?.name) names.push('default')
    } else if (node.isTypeOnly) continue
    const bindings = ts.isImportDeclaration(node) ? node.importClause?.namedBindings : node.exportClause
    if (!bindings || !('elements' in bindings)) continue
    for (const item of bindings.elements) {
      if (!item.isTypeOnly) names.push((item.propertyName ?? item.name).text)
    }
  }
  return names
}

/**
 * Detect packages importing a runtime root solely for protocol helpers.
 * @param owner - package short name.
 * @param sources - production modules for the whole package.
 * @returns diagnostics with the import sites and preferred public entries.
 */
export function checkRootImports(owner: string, sources: readonly ts.SourceFile[]): string[] {
  const errors: string[] = []
  for (const [root, values] of helpers) {
    const sites = sources.filter(file => collectSourceFileUses(file, true, 'specifier').has(root))
    if (!sites.length) continue
    const names = sites.flatMap(file => rootNames(file, root))
    const isolated = root === llm && (owner === 'agent' || owner === 'session')
    if (!isolated && (!names.length || names.some(name => !values.has(name)))) continue
    const leaf = root === llm ? 'llm/message or llm/call-config-equals' : 'session/types'
    errors.push(`${sites.map(file => file.fileName).join(', ')}: ${owner} loads ${root}. Use ${leaf} for protocol values`)
  }
  return errors
}

/**
 * Follow local runtime imports and re-exports from a public protocol entry.
 * @param entry - repository-relative protocol source.
 * @param read - reads repository-relative source files.
 * @returns paths reaching runtime services or leaving the protocol package.
 */
export function checkProtocol(entry: string, read: (file: string) => string): string[] {
  const seen = new Set<string>()
  const allowed = new Set(['brand', 'util-crypto', 'util-values', 'error'].map(name => prefix + name))
  const directory = posix.dirname(entry)
  const errors: string[] = []
  function walk(file: string, via: string[]): void {
    if (seen.has(file)) return
    seen.add(file)
    const source = ts.createSourceFile(file, read(file), ts.ScriptTarget.Latest)
    const chain = [...via, file]
    for (const spec of collectSourceFileUses(source, true, 'specifier')) {
      if (!allowed.has(spec)) errors.push(`Protocol runtime dependency: ${[...chain, spec].join(' → ')}`)
    }
    for (const spec of collectSourceFileUses(source, true, 'local', true)) {
      const target = posix.join(posix.dirname(file), spec)
      if (!target.startsWith(directory + '/') || target === directory + '/index.ts' || spec.startsWith('/')) {
        errors.push(`Protocol runtime dependency: ${[...chain, target].join(' → ')}`)
      } else walk(target, chain)
    }
  }
  walk(entry, [])
  return errors
}

/** Compare declared mount services to the actual function plugin's literal injection list. */
function injections(source: ts.SourceFile): string[] {
  for (const node of source.statements) {
    if (!ts.isVariableStatement(node) || !node.modifiers?.some(m => m.kind === ts.SyntaxKind.ExportKeyword)) continue
    for (const declaration of node.declarationList.declarations) {
      if (!ts.isIdentifier(declaration.name) || declaration.name.text !== 'inject') continue
      const array = declaration.initializer
      if (array && ts.isArrayLiteralExpression(array)) {
        return array.elements.map((item) => {
          if (!ts.isStringLiteralLike(item)) throw new Error(`${source.fileName}: expected literal service name`)
          return item.text
        })
      }
    }
  }
  throw new Error(`${source.fileName}: expected exported literal inject array for composite mount checks`)
}

const mountOwners = new Map([
  ['tool-jobs:composite:jobs', 'tool-jobs'],
  ['command-goal:command:goal', 'command-goal'],
  ['goal-round-driver:driver:goal-round', 'goal-round-driver'],
  ['tool-goal:tool:get_goal', 'tool-goal'],
  ['tool-goal:tool:create_goal', 'tool-goal'],
  ['tool-goal:tool:update_goal', 'tool-goal'],
  ['tool-workflow:composite:workflow', 'tool-workflow'],
  ['tool-memory:composite:memory', 'tool-memory'],
  ['tool-document:composite:office', 'tool-document'],
  ['tool-fs:composite:workspace-reading', 'tool-fs'],
  ['desktop-app:composite:delegation', 'tool-subagent'],
])

/**
 * Match literal adapter registrations and direct inference sites to their catalog owners.
 * @param owner - workspace short name.
 * @param source - production module.
 * @returns discovered registration identifiers and direct model dispatch sites.
 */
export function modelSites(owner: string, source: ts.SourceFile) {
  const providers = new Set<string>()
  let invokes = false
  function visit(node: ts.Node): void {
    if (ts.isCallExpression(node) && ts.isPropertyAccessExpression(node.expression)) {
      const receiver = node.expression.expression
      const method = node.expression.name.text
      if ((ts.isIdentifier(receiver) && receiver.text === 'llm')
        || (ts.isPropertyAccessExpression(receiver) && receiver.name.text === 'llm')) {
        if (method === 'prepareCall' || method === 'stream') invokes = true
        if (method === 'registerAdapter') {
          const id = node.arguments[2]
          if (!id || !ts.isStringLiteralLike(id) || id.text !== `${owner}:provider:llm`) {
            throw new Error(`${source.fileName}: expected literal adapter identity ${owner}:provider:llm`)
          }
          providers.add(id.text)
        }
      }
    }
    ts.forEachChild(node, visit)
  }
  visit(source)
  return { invokes, providers }
}

/**
 * Verify catalog coverage against package sources before evaluating composition scenarios.
 * @param graph - collected workspace catalog.
 * @param root - checkout root.
 * @returns actionable violations in stable order.
 */
export function architectureViolations(graph: Graph, root: string): string[] {
  const read = (file: string) => readFileSync(resolve(root, file), 'utf8')
  const errors: string[] = []
  const entries = new Map<string, ts.SourceFile>()
  const providers = new Set<string>()
  const calls = new Set<string>()
  const protocols = graph.definitions.filter(item => item.kind === 'protocol')
  for (const id of ['llm:protocol:message', 'llm:protocol:types', 'llm:protocol:call-config-equals', 'session:protocol:types']) {
    if (!protocols.some(item => item.id === id)) errors.push(`Missing protected protocol: ${id}`)
  }
  for (const item of protocols) errors.push(...checkProtocol(item.source, read))
  const packages = graph.definitions.filter(item => item.kind === 'package')
  for (const { owner, source } of packages) {
    const dir = posix.dirname(source)
    const sources: ts.SourceFile[] = []
    for (const path of globSync('src/**/*.{ts,tsx,mts}', { cwd: resolve(root, dir) })) {
      if (path.endsWith('.d.ts')) continue
      const file = dir + '/' + path.replaceAll('\\', '/')
      const text = read(file)
      if (!/dsh-(llm|session)|\bllm\b|registerParticipation/u.test(text) && file !== dir + '/src/index.ts') continue
      const module = ts.createSourceFile(file, text, ts.ScriptTarget.Latest)
      if (file === dir + '/src/index.ts') entries.set(owner, module)
      sources.push(module)
      const sites = modelSites(owner, module)
      for (const id of sites.providers) providers.add(id)
      if (sites.invokes) calls.add(file)
      if (text.includes('registerParticipation') && !Object.hasOwn(participants, owner)) {
        checkParticipants(owner, file, text)
      }
    }
    errors.push(...checkRootImports(owner, sources))
  }
  errors.push(...checkCompositions(graph, entries))
  errors.push(...checkModelCoverage(graph, calls, providers))
  return errors.sort()
}

/**
 * Verify that detected calls and adapter registrations agree with the catalog in both directions.
 * @param graph - collected contribution definitions and paths.
 * @param callFiles - source paths containing model dispatch.
 * @param registrations - registered adapter definition IDs.
 * @returns missing and stale catalog claims.
 */
export function checkModelCoverage(graph: Graph, callFiles: ReadonlySet<string>, registrations: ReadonlySet<string>): string[] {
  const errors: string[] = []
  const calls = new Set(callFiles)
  const providers = new Set(registrations)
  if (!calls.size || !providers.size) errors.push('Expected model calls and adapter registrations in workspace sources')
  for (const item of graph.definitions) {
    if (item.kind === 'model-use') {
      if (!callFiles.has(item.source)) errors.push(`${item.id}: missing model call in ${item.source}`)
      calls.delete(item.source)
      if (!graph.relations.some(edge => edge.from === item.id && edge.binding === 'adapter')) {
        errors.push(`${item.id}: missing call-time adapter requirement`)
      }
      // The same conversation operation has a fallback dispatch without a prepared call.
      if (item.id === 'agent-loop:model-use:turn') calls.delete('packages/core/agent-loop/src/output/index.ts')
    }
    if (item.kind === 'provider' && item.key === 'llm') {
      if (!providers.delete(item.id)) errors.push(`${item.id}: missing adapter registration`)
      if (!graph.paths.some(path => path.origin === 'llm:composite:inference' && path.target === item.id)) {
        errors.push(`${item.id}: missing inference path`)
      }
    }
  }
  for (const file of calls) errors.push(`${file}: missing model-use definition`)
  for (const id of providers) errors.push(`${id}: missing provider definition`)
  return errors
}

/**
 * Check shared requirements against plugin injection and validate exported operations.
 * @param graph - validated contribution graph.
 * @param entries - plugin entry modules indexed by workspace owner.
 * @returns misplaced dependencies and missing provision paths.
 */
export function checkCompositions(graph: Graph, entries: ReadonlyMap<string, ts.SourceFile>): string[] {
  const errors: string[] = []
  for (const [id, owner] of mountOwners) {
    const entry = entries.get(owner)
    if (!entry) throw new Error(`Missing plugin entry for ${id}`)
    const actual = injections(entry).sort()
    const declared = graph.relations.filter(edge => edge.from === id && edge.relation === 'requires' && !edge.forOperation)
    const services = declared.map(edge => edge.to.split(':')[2]).sort()
    if (actual.join(',') !== services.join(',') || declared.some(edge => edge.phase !== 'mount' || edge.feature || edge.condition)) {
      errors.push(`${id}: shared requirements must match ${entry.fileName} inject [${actual.join(', ')}], found [${services.join(', ')}]. Put operation requirements on members`)
    }
  }
  const incomingById = Map.groupBy(graph.relations, edge => edge.to)
  const outgoingById = Map.groupBy(graph.relations, edge => edge.from)
  for (const item of graph.definitions) {
    if (item.kind === 'package') continue
    const incoming = incomingById.get(item.id) ?? []
    if (!incoming.some(edge => edge.relation === 'owns')) errors.push(`${item.id}: missing package ownership`)
    const outgoing = outgoingById.get(item.id) ?? []
    if (item.kind === 'provider' && !outgoing.some(edge => edge.relation === 'provides' && edge.to.endsWith(':' + item.key))) {
      errors.push(`${item.id}: missing service implementation edge`)
    }
    if (item.kind === 'exposure' && !outgoing.some(edge => edge.relation === 'exposes')) {
      errors.push(`${item.id}: missing exposed tool`)
    }
    if (item.kind === 'exposure' && item.owner === 'desktop-app' && !outgoing.some(edge => edge.relation === 'selects')) {
      errors.push(`${item.id}: missing delegation provider`)
    }
    if (item.kind !== 'composite') continue
    const members = outgoing.filter(edge => edge.relation === 'contains')
    if (!members.some(edge => edge.member?.operation)) errors.push(`${item.id}: no public operation`)
    if (members.some(edge => !edge.member)) errors.push(`${item.id}: missing composition role`)
  }
  return errors
}
