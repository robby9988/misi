import { spawnSync } from 'node:child_process'
import type { SpawnSyncReturns } from 'node:child_process'
import { statSync } from 'node:fs'
import { availableParallelism, totalmem } from 'node:os'
import { basename, relative, resolve } from 'node:path'
import { fileURLToPath } from 'node:url'
import { defaultParallelism } from './parallelism.ts'

const oxlintCli = fileURLToPath(new URL('../node_modules/oxlint/bin/oxlint', import.meta.url))
const MAX_CAPTURED_OUTPUT_BYTES = 64 * 1024 * 1024
const FIX_FLAGS = new Set(['--fix', '--fix-dangerously', '--fix-suggestions'])

function isFixInvocation(args: readonly string[]): boolean {
  return args.some(arg => FIX_FLAGS.has(arg))
}

function hasOutputFormat(args: readonly string[]): boolean {
  return args.some(arg =>
    arg === '-f'
    || arg.startsWith('-f=')
    || arg === '--format'
    || arg.startsWith('--format='))
}

/** Complete Oxlint child-process arguments and environment. */
export interface OxlintInvocation {
  readonly args: readonly string[]
  readonly env: NodeJS.ProcessEnv
}

/**
 * Apply the repository worker bound to both Oxlint backends.
 * `DSH_OXLINT_THREADS` selects the bound; without it, CI keeps Oxlint's own default and other runs use the
 * [local worker budget](./parallelism.ts). A caller's own `--threads` without `DSH_OXLINT_THREADS` passes through.
 * @param args - Oxlint CLI arguments requested by the caller.
 * @param env - Environment inherited by the Oxlint process.
 * @param cpus - CPU count Node reports for this process.
 * @returns the complete CLI arguments and child environment.
 */
export function resolveOxlintInvocation(
  args: readonly string[],
  env: NodeJS.ProcessEnv,
  cpus: number = availableParallelism(),
): OxlintInvocation {
  const resolvedArgs = [...args]
  if (env.CI === 'true' && !hasOutputFormat(args)) resolvedArgs.push('--format=default')
  const raw = env.DSH_OXLINT_THREADS
  const explicit = raw !== undefined && raw !== ''
  if (explicit) {
    const parsed = Number.parseInt(raw, 10)
    if (!Number.isSafeInteger(parsed) || parsed < 1 || String(parsed) !== raw) {
      throw new Error(`run-oxlint: DSH_OXLINT_THREADS must be a positive integer, got ${JSON.stringify(raw)}.`)
    }
  }
  if (args.some(arg => arg === '--threads' || arg.startsWith('--threads='))) {
    if (explicit) throw new Error('run-oxlint: use DSH_OXLINT_THREADS instead of passing --threads directly.')
    return { args: resolvedArgs, env: { ...env } }
  }
  if (!explicit && env.CI === 'true') return { args: resolvedArgs, env: { ...env } }
  const threads = explicit ? raw : String(defaultParallelism(env, cpus))
  return {
    args: [...resolvedArgs, `--threads=${threads}`],
    env: { ...env, GOMAXPROCS: threads },
  }
}

const VALUE_OPTIONS = new Set([
  '-c', '--config', '--tsconfig', '-A', '--allow', '-W', '--warn', '-D', '--deny',
  '--ignore-path', '--ignore-pattern', '--max-warnings', '-f', '--format', '--debug',
  '--threads', '--report-unused-disable-directives-severity',
])
const BOOLEAN_OPTIONS = new Set([
  '--import-plugin', '--react-plugin', '--jsdoc-plugin', '--jest-plugin', '--vitest-plugin',
  '--jsx-a11y-plugin', '--nextjs-plugin', '--react-perf-plugin', '--promise-plugin', '--node-plugin',
  '--vue-plugin', '--disable-unicorn-plugin', '--disable-oxc-plugin', '--disable-typescript-plugin',
  '--fix', '--fix-dangerously', '--fix-suggestions', '--no-ignore', '--quiet', '--deny-warnings',
  '--silent', '--no-error-on-unmatched-pattern', '--report-unused-disable-directives',
  '--disable-nested-config', '--type-aware', '--type-check',
])
const STREAM_FORMATS = new Set(['default', 'agent', 'github', 'stylish', 'unix'])
const BATCH_FILE_LIMIT = 800
const BATCH_ARGUMENT_BYTES = 24_000
const LOW_MEMORY_BYTES = 18 * 1024 ** 3
const LOW_MEMORY_THREADS = 2

/** Parsed Oxlint arguments; option values remain distinct from lint paths. */
export interface OxlintArguments {
  readonly options: readonly string[]
  readonly paths: readonly string[]
  readonly unknown: boolean
}

/**
 * Separate Oxlint options from positional paths.
 * @param args - Oxlint command-line arguments.
 * @returns options, positional paths, and whether an unrecognized option occurred.
 */
export function splitOxlintArguments(args: readonly string[]): OxlintArguments {
  const options: string[] = []
  const paths: string[] = []
  let unknown = false
  for (let i = 0; i < args.length; i++) {
    const arg = args[i]
    if (arg === undefined) continue
    if (arg === '--') {
      paths.push(...args.slice(i + 1))
      break
    }
    if (VALUE_OPTIONS.has(arg)) {
      options.push(arg)
      const value = args[i + 1]
      if (value !== undefined) {
        options.push(value)
        i++
      }
      continue
    }
    if (arg.startsWith('-') && arg !== '-') {
      options.push(arg)
      const equals = arg.indexOf('=')
      const name = equals === -1 ? arg : arg.slice(0, equals)
      const attachedShort = /^-(?:c|A|W|D|f).+/.test(arg)
      if (!BOOLEAN_OPTIONS.has(name) && !(equals !== -1 && VALUE_OPTIONS.has(name)) && !attachedShort) unknown = true
      continue
    }
    paths.push(arg)
  }
  return { options, paths, unknown }
}

function optionValues(options: readonly string[], names: readonly string[]): string[] {
  const values: string[] = []
  for (let i = 0; i < options.length; i++) {
    const arg = options[i]
    if (arg === undefined) continue
    if (names.includes(arg)) {
      const value = options[++i]
      if (value !== undefined) values.push(value)
    } else if (VALUE_OPTIONS.has(arg)) {
      i++
    } else {
      const match = names.find(name => arg.startsWith(name + '='))
      if (match !== undefined) values.push(arg.slice(match.length + 1))
      else if (names.some(name => name.length === 2 && arg.startsWith(name) && arg.length > 2)) {
        const short = names.find(name => name.length === 2 && arg.startsWith(name))
        if (short !== undefined) values.push(arg.slice(short.length))
      }
    }
  }
  return values
}

function withoutOptions(options: readonly string[], names: readonly string[]): string[] {
  const result: string[] = []
  for (let i = 0; i < options.length; i++) {
    const arg = options[i]
    if (arg === undefined) continue
    const skip = names.includes(arg)
      || names.some(name => name.startsWith('--') && arg.startsWith(name + '='))
      || names.some(name => name.length === 2 && arg.startsWith(name) && arg.length > 2)
    if (VALUE_OPTIONS.has(arg)) {
      const value = options[++i]
      if (!skip) {
        result.push(arg)
        if (value !== undefined) result.push(value)
      }
    } else if (!skip) result.push(arg)
  }
  return result
}

/** Memory and execution settings used to select batched linting. */
export interface OxlintBatchDecision {
  readonly batched: boolean
  readonly automatic: boolean
}

function memoryLimit(): number {
  const total = totalmem()
  const constrained = process.constrainedMemory()
  return constrained > 0 ? Math.min(total, constrained) : total
}

/**
 * Select batched linting. Local whole-repository type-aware runs on machines with
 * at most 18 GiB use sequential batches unless the caller disables them.
 * @param args - Caller arguments, including the optional --batched flag.
 * @param env - Caller environment.
 * @param memory - Available memory capacity in bytes.
 * @param cwd - Directory from which Oxlint runs.
 * @returns whether to batch and whether protection selected it automatically.
 */
export function resolveOxlintBatching(
  args: readonly string[],
  env: NodeJS.ProcessEnv,
  memory: number = memoryLimit(),
  cwd: string = process.cwd(),
): OxlintBatchDecision {
  const end = args.indexOf('--')
  const before = end === -1 ? args : args.slice(0, end)
  const flag = before.includes('--batched')
  const setting = env.DSH_OXLINT_BATCHED
  if (setting !== undefined && setting !== '' && setting !== '0' && setting !== '1') {
    throw new Error(`run-oxlint: DSH_OXLINT_BATCHED must be 0 or 1, got ${JSON.stringify(setting)}.`)
  }
  const parsed = splitOxlintArguments(stripBatchFlag(args))
  const format = optionValues(parsed.options, ['-f', '--format']).at(-1) ?? 'default'
  const supported = !parsed.unknown && (STREAM_FORMATS.has(format) || format === 'json' || format === 'gitlab')
  // Batched discovery lists files with its own `--debug=files`, which Oxlint rejects
  // alongside a caller `--debug`. Debug runs also describe one Oxlint process, so keep them single.
  if (hasDebugOption(parsed.options)) return { batched: false, automatic: false }
  if (flag || setting === '1') return { batched: supported, automatic: false }
  if (setting === '0' || !supported || env.CI === 'true' || memory > LOW_MEMORY_BYTES) return { batched: false, automatic: false }
  const whole = parsed.paths.length === 0
    || (parsed.paths.length === 1 && resolve(cwd, parsed.paths[0] ?? '.') === resolve(cwd))
  const configs = optionValues(parsed.options, ['-c', '--config'])
  const staged = configs.some(config => basename(config) === '.oxlintrc.staged.json')
  const automatic = whole && !staged
  return { batched: automatic, automatic }
}

/** Whether the caller asked Oxlint for debug output (`--debug` or `--debug=...`). */
export function hasDebugOption(options: readonly string[]): boolean {
  return options.some(option => option === '--debug' || option.startsWith('--debug='))
}

function stripBatchFlag(args: readonly string[]): string[] {
  const end = args.indexOf('--')
  return args.filter((arg, index) => arg !== '--batched' || (end !== -1 && index > end))
}

function normalized(path: string): string {
  return path.replaceAll('\\', '/')
}

function packageGroup(path: string): string {
  const parts = normalized(path).split('/')
  if (parts[0] === 'packages' && parts.length > 3) return parts.slice(0, 3).join('/')
  if (parts[0] === 'apps' && parts.length > 2) return parts.slice(0, 2).join('/')
  return parts.length > 1 ? parts[0] ?? '.' : '.'
}

function typeDomain(path: string): 'host' | 'client' {
  const file = normalized(path)
  return file.startsWith('packages/client/') || file.startsWith('apps/web/') || file.includes('.client.')
    ? 'client'
    : 'host'
}

/**
 * Partition discovered files into sequential batches that preserve package groups
 * when they fit and keep Host and Client files in separate processes.
 * @param files - Files selected by Oxlint, after its ignore rules.
 * @param limit - Maximum number of files per batch.
 * @returns disjoint batches covering every input file.
 */
export function createOxlintBatches(files: readonly string[], limit: number = BATCH_FILE_LIMIT): string[][] {
  const groups = new Map<string, string[]>()
  const sorted = [...new Set(files)].sort()
  for (const domain of ['host', 'client'] as const) {
    for (const file of sorted) {
      if (typeDomain(file) !== domain) continue
      const key = domain + ':' + packageGroup(file)
      const group = groups.get(key)
      if (group === undefined) groups.set(key, [file])
      else group.push(file)
    }
  }
  const batches: string[][] = []
  let current: string[] = []
  let currentDomain = ''
  const flush = (): void => {
    if (current.length > 0) batches.push(current)
    current = []
  }
  for (const [key, group] of groups) {
    const domain = key.slice(0, key.indexOf(':'))
    if (domain !== currentDomain) flush()
    currentDomain = domain
    if (group.length <= limit && current.length + group.length > limit) flush()
    for (const file of group) {
      if (current.length >= limit) flush()
      current.push(file)
    }
  }
  flush()
  return batches
}

/** Replace complete subtrees with directory arguments to shorten the child command line. */
function compactBatch(batch: readonly string[], counts: ReadonlyMap<string, number>, directories: readonly string[]): string[] {
  const total = new Map<string, number>()
  for (const file of batch.map(normalized)) {
    const parts = file.split('/')
    for (let i = 1; i < parts.length; i++) {
      const dir = parts.slice(0, i).join('/')
      total.set(dir, (total.get(dir) ?? 0) + 1)
    }
  }
  const result = new Set<string>()
  for (const raw of batch) {
    const file = normalized(raw)
    const parts = file.split('/')
    let target = file.startsWith('-') ? './' + file : raw
    for (let i = 1; i < parts.length; i++) {
      const dir = parts.slice(0, i).join('/')
      const allowed = directories.some(root => root === '.' || dir === root || dir.startsWith(root + '/'))
      if (allowed && !dir.startsWith('-') && total.get(dir) === counts.get(dir)) {
        target = dir
        break
      }
    }
    result.add(target)
  }
  return [...result]
}

function completeFrom(result: { readonly signal: NodeJS.Signals | null; readonly status: number | null }): void {
  if (result.signal !== null) {
    process.kill(process.pid, result.signal)
    return
  }
  process.exitCode = result.status ?? 1
}

interface RunResult {
  readonly status: number
  readonly signal: NodeJS.Signals | null
  readonly stdout: string
}

function runSingle(invocation: OxlintInvocation): void {
  if (!isFixInvocation(invocation.args)) {
    const result = spawnSync(process.execPath, [oxlintCli, ...invocation.args], {
      env: invocation.env,
      stdio: 'inherit',
    })
    if (result.error !== undefined) throw result.error
    completeFrom(result)
    return
  }

  const first = spawnSync(process.execPath, [oxlintCli, ...invocation.args], {
    encoding: 'utf8',
    env: invocation.env,
    maxBuffer: MAX_CAPTURED_OUTPUT_BYTES,
  })
  if (first.error !== undefined) throw first.error
  if (first.signal !== null) {
    completeFrom(first)
    return
  }
  if (first.status === 0) {
    process.stdout.write(first.stdout)
    process.stderr.write(first.stderr)
    process.exitCode = 0
    return
  }

  // Overlapping JS-plugin fixes can expose one more fixable diagnostic after the first pass.
  const second = spawnSync(process.execPath, [oxlintCli, ...invocation.args], {
    env: invocation.env,
    stdio: 'inherit',
  })
  if (second.error !== undefined) throw second.error
  completeFrom(second)
}

function runBatch(invocation: OxlintInvocation, capture: boolean): RunResult {
  const launch = (buffered: boolean): SpawnSyncReturns<string> => {
    const child = buffered
      ? spawnSync(process.execPath, [oxlintCli, ...invocation.args], {
        encoding: 'utf8', env: invocation.env, maxBuffer: MAX_CAPTURED_OUTPUT_BYTES,
      })
      : spawnSync(process.execPath, [oxlintCli, ...invocation.args], {
        encoding: 'utf8', env: invocation.env, stdio: 'inherit',
      })
    if (child.error !== undefined) throw child.error
    return { ...child, stdout: buffered ? child.stdout : '', stderr: buffered ? child.stderr : '' }
  }
  let result = launch(capture || isFixInvocation(invocation.args))
  if (result.signal === null && result.status !== 0 && isFixInvocation(invocation.args)) {
    result = launch(capture)
    if (capture) process.stderr.write(result.stderr)
  } else {
    if (!capture) process.stdout.write(result.stdout)
    process.stderr.write(result.stderr)
  }
  return { status: result.status ?? 1, signal: result.signal, stdout: capture ? result.stdout : '' }
}

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value)
}

function runBatched(args: readonly string[], invocation: OxlintInvocation): void {
  const parsed = splitOxlintArguments(args)
  const discoveryArgs = withoutOptions(
    parsed.options,
    ['--fix', '--fix-dangerously', '--fix-suggestions', '-f', '--format', '--max-warnings', '--threads'],
  )
  const discovery = spawnSync(process.execPath, [
    oxlintCli, ...discoveryArgs, '--debug=files', '--threads=1', '--', ...parsed.paths,
  ], {
    // Discovery only lists files; the lint processes receive the resolved worker settings.
    env: { ...invocation.env, GOMAXPROCS: '1' },
    encoding: 'utf8',
    maxBuffer: MAX_CAPTURED_OUTPUT_BYTES,
  })
  if (discovery.error !== undefined) throw discovery.error
  if (discovery.stderr) process.stderr.write(discovery.stderr)
  if (discovery.signal !== null || discovery.status !== 0) {
    // Configuration and argument errors are reported on standard output.
    if (discovery.stdout) process.stdout.write(discovery.stdout)
    completeFrom(discovery)
    return
  }
  const files = discovery.stdout.split(/\r?\n/u).filter(line => line !== '')
  const directories: string[] = []
  for (const path of parsed.paths.length === 0 ? ['.'] : parsed.paths) {
    try {
      const cwd = process.cwd()
      const absolute = resolve(cwd, path)
      if (statSync(absolute).isDirectory()) directories.push(normalized(relative(cwd, absolute)) || '.')
    } catch {
      // Oxlint discovery has already resolved the caller's selection.
    }
  }
  const counts = new Map<string, number>()
  for (const file of new Set(files.map(normalized))) {
    const parts = file.split('/')
    for (let i = 1; i < parts.length; i++) {
      const dir = parts.slice(0, i).join('/')
      counts.set(dir, (counts.get(dir) ?? 0) + 1)
    }
  }
  const batches: string[][] = []
  const addBatch = (batch: string[]): void => {
    const targets = compactBatch(batch, counts, directories)
    const bytes = targets.reduce((sum, target) => sum + Buffer.byteLength(target) + 3, 0)
    if (bytes > BATCH_ARGUMENT_BYTES && batch.length > 1) {
      const middle = Math.ceil(batch.length / 2)
      addBatch(batch.slice(0, middle))
      addBatch(batch.slice(middle))
    } else batches.push(batch)
  }
  for (const batch of createOxlintBatches(files)) addBatch(batch)
  if (batches.length <= 1) {
    runSingle(invocation)
    return
  }

  const format = optionValues(parsed.options, ['-f', '--format']).at(-1) ?? 'default'
  const structured = format === 'json' || format === 'gitlab'
  const warningLimit = optionValues(parsed.options, ['--max-warnings']).at(-1)
  const globalWarnings = warningLimit !== undefined && Number(warningLimit) !== 0
  let baseOptions = [...parsed.options]
  if (globalWarnings) baseOptions = withoutOptions(baseOptions, ['--max-warnings'])
  if (invocation.env.CI === 'true' && !hasOutputFormat(args)) baseOptions.push('--format=default')
  const threadIndex = invocation.args.findIndex((arg, index) =>
    index === invocation.args.length - 1 && arg.startsWith('--threads='))
  // Caller-supplied thread options are already present in parsed.options.
  if (threadIndex !== -1 && !args.some(arg => arg === '--threads' || arg.startsWith('--threads='))) {
    const thread = invocation.args[threadIndex]
    if (thread !== undefined) baseOptions.push(thread)
  }

  const documents: unknown[] = []
  let status = 0
  let warnings = 0
  let invalidDocument = false
  for (const [index, batch] of batches.entries()) {
    // Standard error keeps machine-readable formats valid on standard output.
    process.stderr.write(
      `run-oxlint: batch ${String(index + 1)}/${String(batches.length)} (${String(batch.length)} files, ${batch[0] ?? ''})\n`,
    )
    const targets = compactBatch(batch, counts, directories)
    const batchArgs = [...baseOptions, '--', ...targets]
    const result = runBatch({ args: batchArgs, env: invocation.env }, structured)
    if (result.signal !== null) {
      completeFrom({ signal: result.signal, status: null })
      return
    }
    if (result.status !== 0 && status === 0) status = result.status
    if (structured) {
      try {
        documents.push(JSON.parse(result.stdout) as unknown)
      } catch {
        invalidDocument = true
        process.stderr.write(result.stdout)
        if (status === 0) status = 1
      }
    }
    if (globalWarnings && result.status === 0) {
      const counted = structured && format === 'json'
        ? documents.at(-1)
        : undefined
      let report = counted
      if (report === undefined) {
        const check = spawnSync(process.execPath, [
          oxlintCli,
          ...withoutOptions(baseOptions, ['--fix', '--fix-dangerously', '--fix-suggestions', '-f', '--format']),
          '--format=json', '--', ...targets,
        ], { encoding: 'utf8', env: invocation.env, maxBuffer: MAX_CAPTURED_OUTPUT_BYTES })
        if (check.error !== undefined) throw check.error
        if (check.signal !== null) {
          completeFrom(check)
          return
        }
        if (check.status !== 0 && status === 0) status = check.status ?? 1
        process.stderr.write(check.stderr)
        report = JSON.parse(check.stdout) as unknown
      }
      if (isRecord(report) && Array.isArray(report.diagnostics)) {
        warnings += report.diagnostics.filter(item => isRecord(item) && item.severity === 'warning').length
      } else {
        throw new Error('run-oxlint: cannot read Oxlint warning counts')
      }
    }
    // An abnormal exit indicates a launcher or runtime failure rather than lint diagnostics.
    if (result.status > 1) break
  }

  if (structured && !invalidDocument) {
    if (format === 'gitlab') {
      const merged: unknown[] = []
      for (const document of documents) {
        if (!Array.isArray(document)) throw new Error('run-oxlint: invalid GitLab report from Oxlint')
        merged.push(...document as unknown[])
      }
      process.stdout.write(JSON.stringify(merged, null, 2) + '\n')
    } else {
      const first = documents[0]
      if (!isRecord(first)) throw new Error('run-oxlint: invalid JSON report from Oxlint')
      const diagnostics: unknown[] = []
      let count = 0
      for (const document of documents) {
        if (!isRecord(document) || !Array.isArray(document.diagnostics) || typeof document.number_of_files !== 'number') {
          throw new Error('run-oxlint: invalid JSON report from Oxlint')
        }
        diagnostics.push(...document.diagnostics as unknown[])
        count += document.number_of_files
      }
      process.stdout.write(JSON.stringify({ ...first, diagnostics, number_of_files: count }, null, 2) + '\n')
    }
  }
  if (globalWarnings && warnings > Number(warningLimit)) {
    process.stderr.write(`run-oxlint: exceeded maximum number of warnings (${warningLimit}). Found ${String(warnings)}.\n`)
    if (status === 0) status = 1
  }
  process.exitCode = status
}

function main(): void {
  const callerArgs = process.argv.slice(2)
  const memory = memoryLimit()
  const decision = resolveOxlintBatching(callerArgs, process.env, memory)
  const args = stripBatchFlag(callerArgs)
  let invocation = resolveOxlintInvocation(args, process.env)
  const terminator = callerArgs.indexOf('--')
  const beforeTerminator = terminator === -1 ? callerArgs : callerArgs.slice(0, terminator)
  // An inherited environment setting preserves existing invocations that cannot be batched.
  if (beforeTerminator.includes('--batched') && !decision.batched
    && !hasDebugOption(splitOxlintArguments(args).options)) {
    throw new Error('run-oxlint: batched mode does not support this format or option; '
      + 'use --format default or json.')
  }
  const explicitThreads = (process.env.DSH_OXLINT_THREADS !== undefined && process.env.DSH_OXLINT_THREADS !== '')
    || args.some(arg => arg === '--threads' || arg.startsWith('--threads='))
  if (!explicitThreads && (decision.batched || (process.env.CI !== 'true' && memory <= LOW_MEMORY_BYTES))) {
    const existing = invocation.args.find(arg => arg.startsWith('--threads='))
    const threads = existing === undefined
      ? LOW_MEMORY_THREADS
      : Math.min(LOW_MEMORY_THREADS, Number(existing.slice('--threads='.length)))
    invocation = {
      args: [...withoutOptionsBeforeTerminator(invocation.args), `--threads=${String(threads)}`],
      env: { ...invocation.env, GOMAXPROCS: String(threads) },
    }
  }
  if (decision.batched) runBatched(args, invocation)
  else runSingle(invocation)
}

function withoutOptionsBeforeTerminator(args: readonly string[]): string[] {
  const last = args.at(-1)
  return last !== undefined && last.startsWith('--threads=') && args.length > 0 ? args.slice(0, -1) : [...args]
}

const entrypoint = process.argv[1]
if (entrypoint !== undefined && resolve(entrypoint) === fileURLToPath(import.meta.url)) main()
