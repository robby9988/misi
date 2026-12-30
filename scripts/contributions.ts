/** Assemble the source contribution graph from existing catalogs and shipped configuration. */

import { existsSync, globSync, readFileSync } from 'node:fs'
import { resolve } from 'node:path'
import { parseArgs } from 'node:util'
import { load } from 'js-yaml'
import ts from 'typescript'
import { inject as workflowServices } from '@deepseek-ai/dsh-tool-workflow'
import { composeEntries, loadOverlayPatches } from '../packages/boot/app-boot/src/index.ts'
import { isCordisGroupEntry, presetDefinitions } from './cordis-yaml.ts'
import { contributionGraph, dependencyImpact, type Contribution, type ContributionId, type ContributionLink } from './contribution-model.ts'
import { checkParticipants, participants } from './contribution-participation.ts'
import { protocolImports, sourceDefinitions } from './contribution-source.ts'
import { describeContribution } from './contribution-facets.ts'
import { parseEvidence, resolveComposition, renderResolution } from './contribution-resolver.ts'
import { SERVICE_ROLES } from './gen-doc-graphs.ts'
import { collectToolCatalog } from './gen-tool-catalog.ts'
import { readWorkspaceManifests } from './workspace-manifests.ts'

const root = resolve(import.meta.dirname, '..')
const prefix = '@deepseek-ai/dsh-'
const adaptive = 'packages/bundle/desktop-app/presets/adaptive.patch.yml'

// A model consumer describes a use of inference. It cannot promise a specific adapter or deployment.
const modelUses = [
  ['agent-loop', 'turn', 'Conversation and tool selection', 'input/index.ts'],
  ['compaction-basic', 'summary', 'Conversation summary', 'summarizer.ts'],
  ['compact-recallable', 'summary', 'Recallable history summary', 'summarizer.ts'],
  ['tool-memory', 'extract', 'Extract memory candidates', 'output/extractor.ts'],
  ['session-title-llm', 'title', 'Session title generation', 'index.ts'],
  ['experimental-auto-review', 'review', 'Operation review', 'index.ts'],
  ['timeline', 'report', 'Timeline report generation', 'summary.ts'],
] as const

function delegationRows(rows: unknown[]): { id: string; name: string; provider: string }[] {
  return rows.flatMap((row) => {
    if (typeof row !== 'object' || !row || ('disabled' in row && row.disabled === true)) return []
    if (isCordisGroupEntry(row)) return delegationRows(row.config)
    if (!('name' in row) || row.name !== prefix + 'tool-subagent') return []
    const config = 'config' in row && row.config
    if (!('id' in row) || typeof row.id !== 'string' || !config || typeof config !== 'object'
      || !('provider' in config) || typeof config.provider !== 'string') {
      throw new Error(`${adaptive}: missing delegation identity or provider`)
    }
    const name = 'toolName' in config ? config.toolName : 'subagent'
    if (typeof name !== 'string') throw new Error(`${adaptive}: invalid delegation tool name`)
    return [{ id: row.id, name, provider: config.provider }]
  })
}

/**
 * Collect the validated workspace catalog and provision paths.
 * @param inspect - Optional per-package consumer of the same implementation modules, before releasing the syntax trees.
 * @returns definitions with owner, roles, event participation and dependencies.
 */
export async function collectContributions(
  inspect?: (owner: string, dir: string, sources: readonly ts.SourceFile[], owners: ReadonlySet<string>) => void,
) {
  const definitions: Contribution[] = []
  const links: ContributionLink[] = []
  const packages = new Map<string, { dir: string; version: string }>()
  for (const { dir, manifest } of readWorkspaceManifests(root)) {
    if (!dir.startsWith('packages/')) continue
    if (!manifest.name?.startsWith(prefix) || !manifest.version) throw new Error(`Missing package identity: ${dir}`)
    const owner = manifest.name.slice(prefix.length)
    packages.set(owner, { dir, version: manifest.version })
    definitions.push({
      owner, kind: 'package', key: 'root', packageVersion: manifest.version,
      description: manifest.name, source: `${dir}/package.json`,
    })
  }

  function define(owner: string, kind: Contribution['kind'], key: string, description: string, source?: string,
    participation?: Contribution['participation']): ContributionId {
    const pkg = packages.get(owner)
    if (!pkg) throw new Error(`Unknown contribution owner: ${owner}`)
    definitions.push({
      ...participation ? { participation } : {},
      owner, kind, key, description, source: source ?? `${pkg.dir}/package.json`, packageVersion: pkg.version,
    })
    const id: ContributionId = `${owner}:${kind}:${key}`
    links.push({ from: `${owner}:package:root`, relation: 'owns', to: id })
    return id
  }

  const protocols = new Map<string, ContributionId>([
    [prefix + 'llm', 'llm:package:root'],
    [prefix + 'session', 'session:package:root'],
  ])
  for (const [owner, key, description] of [
    ['llm', 'message', 'Message construction and content helpers'],
    ['llm', 'types', 'Model request and response types'],
    ['llm', 'call-config-equals', 'Stateless call configuration comparison'],
    ['session', 'types', 'Session identifiers, positions, events and writer version'],
  ] as const) {
    const source = `${packages.get(owner)?.dir}/src/${key}.ts`
    protocols.set(`${prefix}${owner}/${key}`, define(owner, 'protocol', key, description, source))
  }

  const services = new Map<string, ContributionId>()
  function service(key: string): ContributionId {
    const id = services.get(key)
    if (!id) throw new Error(`Unknown service: ctx.${key}`)
    return id
  }

  for (const role of SERVICE_ROLES) {
    const owner = role.pkg === 'inspector' ? 'experimental-inspector' : role.pkg
    const to = define(owner, 'service', role.key, role.title)
    if (services.has(role.key)) throw new Error(`Ambiguous service: ${role.key}`)
    services.set(role.key, to)
    for (const consumer of role.consumers ?? []) {
      const pkg = consumer === 'skill-market/tools' ? 'skill-market' : consumer
      links.push({ from: `${pkg}:package:root`, relation: 'uses', to })
    }
    for (const provider of role.implementations ?? []) {
      const from = define(provider, 'provider', role.key, `${provider} implementation of ctx.${role.key}`)
      links.push({ from, relation: 'provides', to })
    }
  }

  const mock = define('llm-mock', 'provider', 'llm', 'Experimental mock adapter', 'packages/experimental/llm-mock/src/index.ts')
  links.push({ from: mock, relation: 'provides', to: service('llm') })

  define('tool-registry-native', 'tool', 'load_tools', 'Load deferred declarations', 'packages/core/tool-registry-native/src/on-demand.ts')
  define('tool-registry-ptc', 'tool', 'run_program', 'Call native bindings through a program', 'packages/core/tool-registry-ptc/src/index.ts')
  for (const entry of await collectToolCatalog()) {
    const owner = entry.pkg.slice(prefix.length)
    for (const schema of entry.schemas) {
      define(owner, 'tool', schema.name, schema.description || schema.name, entry.sources[schema.name])
    }
    // Requirements in the tool manifest apply to the package, sometimes only to one operation.
    for (const condition of entry.requires) {
      for (const match of condition.matchAll(/\bctx\.(\w+)/gu)) {
        const key = match[0].slice(4)
        links.push({ from: `${owner}:package:root`, relation: 'requires', to: service(key), condition })
      }
    }
  }

  const owners = new Set(packages.keys())
  for (const [owner, { dir }] of packages) {
    if (Object.hasOwn(participants, owner)) {
      const source = `${dir}/src/index.ts`
      for (const effect of checkParticipants(owner, source, readFileSync(resolve(root, source), 'utf8'))) {
        const { kind, key, surface, delivery, events, description } = effect
        const from = define(owner, kind, key, description, source, { surface, delivery, events })
        for (const key of effect.requires) {
          links.push({ from, relation: 'requires', to: service(key), phase: key === 'fs' ? 'step' : 'mount' })
        }
        for (const key of effect.uses ?? []) links.push({ from, relation: 'uses', to: service(key) })
      }
    }
    const sources: ts.SourceFile[] = []
    for (const path of globSync('src/**/*.{ts,tsx,mts}', { cwd: resolve(root, dir) })) {
      const source = `${dir}/${path.replaceAll('\\', '/')}`
      const text = readFileSync(resolve(root, source), 'utf8')
      const implementation = !source.endsWith('.d.ts')
      const protocol = implementation && (text.includes('@deepseek-ai/dsh-llm') || text.includes('@deepseek-ai/dsh-session'))
      if (!(inspect && implementation) && !protocol && !text.includes('stateVersion') && !text.includes('commands')) continue
      const module = ts.createSourceFile(source, text, ts.ScriptTarget.Latest)
      if (inspect && implementation) sources.push(module)
      if (protocol) links.push(...protocolImports(owner, module, protocols))
      if (!source.endsWith('.ts')) continue
      for (const item of sourceDefinitions(module)) {
        const from = define(owner, item.kind, item.key, item.description, source)
        links.push({ from, relation: 'uses', to: service(item.kind === 'projection' ? 'sessionProjections' : 'commands') })
      }
    }
    inspect?.(owner, dir, sources, owners)
    for (const file of globSync(['assets/*/SKILL.md', 'skills/*/SKILL.md'], { cwd: resolve(root, dir) })) {
      const source = `${dir}/${file.replaceAll('\\', '/')}`
      const front = /^---\r?\n([\s\S]+?)\r?\n---/u.exec(readFileSync(resolve(root, source), 'utf8'))
      const meta = load(front?.[1] ?? '')
      if (!meta || typeof meta !== 'object' || !('name' in meta) || typeof meta.name !== 'string') {
        throw new Error(`Missing skill name: ${source}`)
      }
      const description = 'description' in meta && typeof meta.description === 'string' ? meta.description : meta.name
      define(owner, 'skill', meta.name, description, source)
    }
  }

  for (const [owner, key, purpose, file] of modelUses) {
    const pkg = packages.get(owner)
    if (!pkg) throw new Error(`Unknown model consumer: ${owner}`)
    const from = define(owner, 'model-use', key, purpose, `${pkg.dir}/src/${file}`)
    links.push({ from, relation: 'requires', to: service('llm'), phase: 'call', binding: 'adapter' })
  }

  const office = define('tool-document', 'composite', 'office', 'Skill-activated document operations')
  const skill: ContributionId = 'skill-office:skill:office'
  links.push({ from: office, relation: 'contains', to: skill, member: { role: 'guide', mode: 'optional' } })
  for (const dependency of ['tools', 'fs', 'workingDirectory', 'agents']) {
    links.push({ from: office, relation: 'requires', to: service(dependency), phase: 'mount' })
  }
  for (const [key, operation, result] of [
    ['document_render', 'preview', 'page-images'],
    ['document_convert', 'convert', 'temporary-file'],
    ['document_recalculate', 'recalculate', 'temporary-workbook'],
  ] as const) {
    const tool: ContributionId = `tool-document:tool:${key}`
    links.push(
      { from: office, relation: 'contains', to: tool, member: { role: operation, mode: 'conditional', operation, result },
        gate: 'office.active', condition: 'Office tools activated for this Agent by skill load, direct invocation or restored native declaration' },
      { from: skill, relation: 'activates', to: tool, phase: 'activation', condition: 'Configured skill, effective at next capture' },
      { from: tool, relation: 'uses', to: service('officeKit') },
      { from: tool, relation: 'requires', to: service('officeKit'), phase: 'call' },
    )
    if (key === 'document_render') {
      links.push(
        { from: tool, relation: 'requires', to: service('attachments'), phase: 'call' },
        { from: tool, relation: 'requires', to: service('llm'), feature: 'imageInput', phase: 'call' },
      )
    }
  }

  const factory = define('mcp-client', 'factory', 'remote-tools', 'Tools discovered per MCP connection generation',
    'packages/mcp/mcp-client/src/tools.ts')
  links.push({ from: factory, relation: 'requires', to: service('tools'), phase: 'activation' })
  const mcp = define('mcp-client', 'composite', 'server', 'MCP discovery and dynamic tool publication')
  links.push({ from: mcp, relation: 'contains', to: factory,
    member: { role: 'publisher', mode: 'required', operation: 'publish', result: 'remote-tools' } })
  for (const item of definitions) {
    if (item.owner === 'mcp-client' && item.kind === 'tool') {
      links.push({ from: mcp, relation: 'contains', to: `mcp-client:tool:${item.key}`, condition: 'Catalog example in search mode',
        gate: 'mcp.searchMode', member: { role: item.key, mode: 'conditional' } })
    }
  }

  const reading = define('tool-fs', 'composite', 'workspace-reading', 'Read workspace files with optional metadata, images and instructions')
  for (const key of ['tools', 'fs', 'systemPrompt', 'workingDirectory']) {
    links.push({ from: reading, relation: 'requires', to: service(key), phase: 'mount' })
  }
  const touch = 'agent-instructions:feedback:file-touch'
  const instructions = 'agent-instructions:context:workspace'
  for (const key of ['read', 'write', 'edit']) links.push({ from: touch, relation: 'observes', to: `tool-fs:tool:${key}` })
  links.push(
    { from: touch, relation: 'feeds', to: instructions, phase: 'step' },
    { from: reading, relation: 'contains', to: 'tool-fs:tool:read',
      member: { role: 'reader', mode: 'required', operation: 'read', result: 'text' } },
    { from: reading, relation: 'contains', to: 'tool-fs:tool:read_image',
      member: { role: 'viewer', mode: 'optional', operation: 'image', result: 'image' } },
    { from: 'tool-fs:tool:read_image', relation: 'requires', to: service('attachments'), phase: 'activation' },
    { from: 'tool-fs:tool:read_image', relation: 'requires', to: service('llm'), phase: 'call', feature: 'imageInput' },
    { from: reading, relation: 'contains', to: 'tool-fs:tool:file_metadata',
      member: { role: 'metadata-reader', mode: 'optional', operation: 'metadata', result: 'metadata-record', arguments: { action: 'read' } } },
    { from: 'tool-fs:tool:file_metadata', relation: 'requires', to: service('fs'), phase: 'activation', feature: 'supportsCompanionMetadata' },
    { from: reading, relation: 'contains', to: instructions,
      member: { role: 'context', mode: 'optional', operation: 'instructions', result: 'workspace-instructions' } },
    { from: reading, relation: 'contains', to: touch,
      member: { role: 'feedback', mode: 'optional', operation: 'refresh', result: 'pending-instructions' } },
  )

  const goal = define('goal', 'composite', 'goal', 'Inspect, manage or continue a same-session goal')
  links.push(
    { from: goal, relation: 'contains', to: 'goal:projection:goal',
      member: { role: 'history', mode: 'required', operation: 'inspect', result: 'projection' } },
    { from: 'goal:projection:goal', relation: 'requires', to: service('sessionProjections'), phase: 'mount' },
    { from: goal, relation: 'contains', to: 'command-goal:command:goal',
      member: { role: 'human', mode: 'optional', operation: 'manage', result: 'command-result' } },
    { from: goal, relation: 'contains', to: 'goal-round-driver:driver:goal-round',
      member: { role: 'continuation', mode: 'optional', operation: 'continue', result: 'next-turn' },
      gate: 'goal.schedulerReady', condition: 'Live idle Agent, no competing input, checkpoint and any descendant work settled' },
  )
  for (const key of ['commands', 'goals']) {
    links.push({ from: 'command-goal:command:goal', relation: 'requires', to: service(key), phase: 'mount' })
  }
  for (const feature of ['active', 'armed', 'roundAvailable']) {
    links.push({ from: goal, relation: 'requires', to: service('goals'), phase: 'background', feature, forOperation: 'continue' })
  }
  for (const [operation, name, authority] of [
    ['read', 'get_goal', {}],
    ['create', 'create_goal', { gate: 'goal.directHuman', condition: 'Direct human input in the current root turn' }],
    ['update', 'update_goal', { gate: 'goal.updateAuthorized', condition: 'Authority for the requested action and goal revision' }],
  ] as const) {
    const tool: ContributionId = `tool-goal:tool:${name}`
    links.push(
      { from: goal, relation: 'contains', to: tool, ...authority,
        member: { role: name, mode: 'optional', operation, result: 'goal-view' } },
      { from: goal, relation: 'requires', to: service('agents'), phase: 'call', feature: 'currentOpenTurn', forOperation: operation },
    )
    for (const key of ['agents', 'goals', 'tools', 'systemPrompt']) {
      links.push({ from: tool, relation: 'requires', to: service(key), phase: 'mount' })
    }
  }

  const jobs = define('tool-jobs', 'composite', 'jobs', 'List visible jobs, collect output or request cancellation')
  for (const key of ['tools', 'jobs', 'systemPrompt']) {
    links.push({ from: jobs, relation: 'requires', to: service(key), phase: 'mount' })
  }
  links.push(
    { from: jobs, relation: 'contains', to: 'tool-jobs:tool:job_list',
      member: { role: 'inventory', mode: 'required', operation: 'list', result: 'job-snapshots' } },
    { from: jobs, relation: 'contains', to: 'tool-jobs:tool:job_output',
      member: { role: 'collect', mode: 'optional', operation: 'output', result: 'job-read', arguments: { wait: false } } },
    { from: jobs, relation: 'contains', to: 'tool-jobs:tool:job_output',
      member: { role: 'wait-and-collect', mode: 'optional', operation: 'wait', result: 'job-read', arguments: { wait: true } } },
    { from: jobs, relation: 'contains', to: 'tool-jobs:tool:job_kill',
      member: { role: 'cancel', mode: 'optional', operation: 'kill', result: 'cancellation-outcome' } },
  )
  for (const tool of ['job_output', 'job_kill'] as const) {
    links.push({ from: `tool-jobs:tool:${tool}`, relation: 'requires', to: service('jobs'), phase: 'call', feature: 'targetVisible' })
  }

  const workflow = define('tool-workflow', 'composite', 'workflow', 'Run a script inline or deliver its result through an owned job')
  const script: ContributionId = 'tool-workflow:tool:workflow'
  for (const key of workflowServices) {
    links.push({ from: workflow, relation: 'requires', to: service(key), phase: 'mount' })
  }
  links.push(
    { from: script, relation: 'requires', to: service('tools'), phase: 'call', feature: 'callingAgent' },
    { from: workflow, relation: 'contains', to: script,
      member: { role: 'immediate', mode: 'required', operation: 'foreground', result: 'value', registeredName: true } },
    { from: workflow, relation: 'contains', to: script,
      gate: 'workflow.enableRunInBackground', condition: 'Background runs enabled for this tool',
      member: { role: 'deferred', mode: 'optional', operation: 'background', result: 'job', registeredName: true,
        arguments: { run_in_background: true } } },
    { from: workflow, relation: 'requires', to: service('jobs'), phase: 'call', feature: 'controller', forOperation: 'background' },
  )

  const memory = define('tool-memory', 'composite', 'memory', 'Memory operations, baseline and optional extraction')
  for (const dependency of ['agents', 'memory', 'tools', 'systemPrompt', 'sessionProjections', 'workingDirectory']) {
    links.push({ from: memory, relation: 'requires', to: service(dependency), phase: 'mount' })
  }
  links.push(
    { from: memory, relation: 'contains', to: 'tool-memory:projection:memoryBaseline', member: { role: 'baseline', mode: 'required' } },
    { from: memory, relation: 'contains', to: 'tool-memory:composite:extraction', condition: 'Auto-extraction enabled',
      gate: 'memory.autoExtract', member: { role: 'extractor', mode: 'conditional', operation: 'extract', result: 'memory-admission' } },
    { from: memory, relation: 'uses', to: service('memory') },
  )
  for (const item of definitions) {
    if (item.owner === 'tool-memory' && item.kind === 'tool') {
      const operation = item.key.replace(/^memory_/u, '')
      links.push({ from: memory, relation: 'contains', to: `tool-memory:tool:${item.key}`,
        member: { role: operation, mode: 'required', operation, result: item.key } })
    }
  }

  const extraction = define('tool-memory', 'composite', 'extraction', 'Produce long-term memory candidates')
  links.push(
    { from: extraction, relation: 'contains', to: 'tool-memory:model-use:extract',
      member: { role: 'extractor', mode: 'required', operation: 'extract', result: 'memory-candidates' } },
    { from: extraction, relation: 'requires', to: service('sessionQuery'), phase: 'background' },
  )
  const inference = define('llm', 'composite', 'inference', 'Candidate adapters for model calls')
  links.push({ from: inference, relation: 'requires', to: service('llm'), phase: 'call', binding: 'adapter' })
  for (const item of definitions) {
    if (item.kind !== 'provider' || item.key !== 'llm') continue
    links.push({
      from: inference, relation: 'contains', to: `${item.owner}:provider:llm`,
      member: { role: 'adapter', mode: 'select', operation: 'generate', result: 'model-stream' },
      gate: `route.${item.owner}`, condition: 'Requires a matching active provider route and model in the current service',
    })
  }
  const desktop = composeEntries(['packages/bundle/base/cordis.patch.yml', 'packages/bundle/desktop-app/cordis.patch.yml', adaptive]
    .map(file => loadOverlayPatches('contributions', resolve(root, file))))
  const presets = presetDefinitions(desktop)
  const delegation = delegationRows(presets.find(p => p.id === 'adaptive')?.plugins ?? [])
  if (!delegation.length) throw new Error(`No delegation entries in ${adaptive}`)
  const backends = new Map<string, ContributionId>()
  for (const entry of desktop) {
    const config: unknown = entry.config
    if (entry.disabled === true || !entry.name.startsWith(prefix) || !config || typeof config !== 'object'
      || !('providerName' in config) || typeof config.providerName !== 'string') continue
    const owner = entry.name.slice(prefix.length)
    if (!definitions.some(item => item.kind === 'provider' && item.key === 'subagents' && item.owner === owner)) continue
    if (backends.has(config.providerName)) throw new Error(`Duplicate delegation provider: ${config.providerName}`)
    backends.set(config.providerName, `${owner}:provider:subagents`)
  }
  const delegate = define('desktop-app', 'composite', 'delegation', 'Adaptive delegation entries', adaptive)
  for (const dependency of ['tools', 'subagents', 'systemPrompt']) {
    links.push({ from: delegate, relation: 'requires', to: service(dependency), phase: 'mount' })
  }
  for (const row of delegation) {
    const backend = backends.get(row.provider)
    if (!backend) throw new Error(`Unknown delegation provider: ${row.provider}`)
    const from = define('desktop-app', 'exposure', `adaptive/${row.id}`, row.name, adaptive)
    links.push(
      { from: delegate, relation: 'contains', to: from,
        member: { role: row.name, mode: 'required', operation: row.name, result: 'delegated-run' } },
      { from, relation: 'exposes', to: 'tool-subagent:tool:subagent', publicName: row.name, providerName: row.provider },
      { from, relation: 'selects', to: backend },
    )
  }

  for (const owner of Object.keys(participants)) {
    if (!packages.has(owner)) throw new Error(`Missing participation owner: ${owner}`)
  }
  for (const kind of ['projection', 'command', 'tool'] as const) {
    if (!definitions.some(item => item.kind === kind)) throw new Error(`No ${kind} definitions found`)
  }
  for (const item of definitions) {
    if (!existsSync(resolve(root, item.source))) throw new Error(`Missing contribution source: ${item.source}`)
  }
  const described = definitions.map((item) => {
    const domain = packages.get(item.owner)?.dir.split('/')[1]
    if (!domain) throw new Error(`Missing workspace domain: ${item.owner}`)
    return { ...item, facets: describeContribution(item, domain) }
  })
  return contributionGraph(described, links)
}

async function main(): Promise<void> {
  const { values, positionals } = parseArgs({
    allowPositionals: true,
    options: {
      json: { type: 'boolean' }, paths: { type: 'boolean' }, impact: { type: 'boolean' },
      architecture: { type: 'boolean' },
      tasks: { type: 'boolean' }, session: { type: 'string' },
      resolve: { type: 'boolean' }, facts: { type: 'string' }, prefer: { type: 'string' },
      event: { type: 'string' }, delivery: { type: 'string' },
      domain: { type: 'string' }, role: { type: 'string' }, flow: { type: 'string' }, operation: { type: 'string' },
      kind: { type: 'string' }, scope: { type: 'string' }, phase: { type: 'string' }, resource: { type: 'string' },
    },
  })
  if (!values.architecture && positionals.length > 1) throw new Error('Expected one owner, local key, public name or ID')
  const [query] = positionals
  if (values.architecture) {
    if (Object.keys(values).some(key => key !== 'architecture' && key !== 'json')) {
      throw new Error('Use contributions [packages...] --architecture [--json]')
    }
    const { workspaceArchitecture, selectPackages } = await import('./contribution-architecture.ts')
    const { packages, violations } = await workspaceArchitecture(collectContributions, root)
    const rows = selectPackages(packages, positionals)
    if (values.json) console.log(JSON.stringify({ packages: rows, violations }, null, 2))
    else {
      for (const row of rows) {
        console.log(`${row.owner} · ${row.dir} · ${row.files} files · ${row.dependencies.length} dependencies · ${row.consumers.length} importers · ${row.configuration.length} patches`)
        if (query) {
          for (const key of ['input', 'output', 'dependencies', 'consumers', 'configuration', 'contributions'] as const) {
            console.log(`  ${key}: ${row[key].join(', ') || '—'}`)
          }
        }
      }
      for (const message of violations) console.error(message)
    }
    if (violations.length) process.exitCode = 1
    return
  }
  const graph = await collectContributions()
  if (values.tasks || values.session !== undefined) {
    if (!values.tasks || !query || Object.keys(values).some(key => !['tasks', 'session', 'json'].includes(key))) {
      throw new Error('Use contributions <owner, key or ID> --tasks [--session file] [--json]')
    }
    const { queryBindings } = await import('./tasks.ts')
    queryBindings(graph, values.session, { json: values.json === true }, query)
  } else if (values.impact) {
    if (!query || Object.keys(values).some(key => key !== 'impact' && key !== 'json')) {
      throw new Error('Use contributions <service or protocol ID> --impact [--json]')
    }
    const impact = dependencyImpact(graph, query)
    if (values.json) {
      console.log(JSON.stringify(impact, null, 2))
    } else {
      console.log(`${query} · ${impact.references.length} source links · ${impact.uses.length} uses · ${impact.requirements.length} requirements · ${impact.paths.length} paths`)
      for (const edge of impact.references) {
        console.log(`  ${edge.relation} ${edge.usage?.names.join(', ')} · ${edge.usage?.source}`)
      }
      for (const edge of impact.uses) console.log(`  uses ${edge.from}`)
      for (const edge of impact.requirements) {
        const detail = [edge.forOperation, edge.phase, edge.feature, edge.binding, edge.condition].filter(Boolean).join(' · ')
        console.log(`  requires ${edge.from} · ${detail}`)
      }
      for (const path of impact.paths) {
        const steps = path.steps.map(step => step.member?.operation ? `${step.member.operation} → ${step.to}` : step.to)
        console.log(`  path ${[path.origin, ...steps].join(' → ')}`)
      }
    }
  } else if (values.resolve) {
    if (!query) throw new Error('Specify a composite name or ID, for example: contributions office --resolve')
    for (const key of Object.keys(values)) {
      if (!['resolve', 'facts', 'prefer', 'operation', 'json'].includes(key)) throw new Error(`Cannot combine --resolve with --${key}`)
    }
    const evidence = values.facts === undefined ? {} : parseEvidence(readFileSync(values.facts, 'utf8'))
    const report = resolveComposition(graph, query, {
      required: values.operation?.split(',').map(name => name.trim()) ?? [],
      preferred: values.prefer?.split(',').map(name => name.trim()) ?? [],
      evidence,
    })
    console.log(values.json ? JSON.stringify(report, null, 2) : renderResolution(report))
  } else if (values.facts !== undefined || values.prefer !== undefined) {
    throw new Error('--facts and --prefer require --resolve')
  } else if (query || Object.keys(values).length) {
    const definitions = graph.definitions.filter((item) => {
      const facets = item.facets
      if (!facets) return false
      if (query && ![item.id, item.owner, item.key].includes(query) && !(item.kind === 'exposure' && item.description === query)) return false
      return (!values.event || item.participation?.events.includes(values.event))
        && (!values.delivery || item.participation?.delivery === values.delivery)
        && (!values.kind || item.kind === values.kind)
        && (!values.domain || facets.domain === values.domain)
        && (!values.scope || facets.scope === values.scope)
        && (!values.role || facets.roles.includes(values.role))
        && (!values.resource || facets.resources.includes(values.resource))
        && (!values.flow || facets.flow.some(flow => flow === values.flow))
        && (!values.phase || facets.phases.some(phase => phase === values.phase))
    })
    if (!definitions.length) throw new Error('No contribution matching the requested identity and facets')
    const ids = new Set(definitions.map(item => item.id))
    const relations = graph.relations.filter(link => ids.has(link.from) || ids.has(link.to))
    const paths = graph.paths.filter((path) => {
      const matches = path.steps.some(step => ids.has(step.from) || ids.has(step.to))
      return matches && (!values.operation || path.steps.some(step => step.member?.operation === values.operation))
    })
    if (values.operation && !paths.length) throw new Error(`No matching operation: ${values.operation}`)
    console.log(JSON.stringify(values.paths || values.operation ? paths : { definitions, relations, paths }, null, 2))
  } else {
    for (const item of graph.definitions) {
      if (item.kind === 'composite' || item.kind === 'model-use') resolveComposition(graph, item.id)
    }
    console.log(`contributions: ${graph.definitions.filter(item => item.kind !== 'package').length} definitions, ${graph.relations.length} relations`)
    console.log(`  provision paths: ${graph.paths.length}`)
    for (const [kind, items] of Map.groupBy(graph.definitions, item => item.kind)) console.log(`  ${kind}: ${items.length}`)
  }
}

if (process.argv[1] && import.meta.filename === resolve(process.argv[1])) await main()
