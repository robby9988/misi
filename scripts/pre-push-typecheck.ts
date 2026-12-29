/**
 * Decide whether the pre-push hook can skip `pnpm run typecheck`.
 *
 * Git passes `<local ref> <local oid> <remote ref> <remote oid>` lines on stdin and the
 * remote name as the hook's first argument. The hook skips typecheck only when every
 * pushed ref is a deletion or changes documentation only. Any code, configuration,
 * script, native, workflow, or generated path, and any ref this script cannot classify,
 * runs typecheck. `DSH_PRE_PUSH_TYPECHECK=1` always runs it.
 */

import { spawnSync } from 'node:child_process'
import { readFileSync } from 'node:fs'
import { resolve } from 'node:path'
import { isDocumentation } from './dev-plan.ts'
import { pnpmCommand } from './release/process.ts'

const ZERO_OID = /^0+$/u
const OID = /^(?:[0-9a-f]{40}|[0-9a-f]{64})$/u

/** One ref update Git reports to a pre-push hook. */
export interface PrePushUpdate {
  readonly localRef: string
  readonly localOid: string
  readonly remoteRef: string
  readonly remoteOid: string
}

/** Whether pre-push should run typecheck, and the one-line explanation. */
export interface PrePushDecision {
  readonly run: boolean
  readonly message: string
}

function git(root: string, args: readonly string[]): { status: number | null; stdout: Buffer } {
  const result = spawnSync('git', ['-C', root, '-c', 'core.fsmonitor=false', ...args], {
    env: { ...process.env, GIT_OPTIONAL_LOCKS: '0', LANG: 'C', LC_ALL: 'C' },
    maxBuffer: 64 * 1024 * 1024,
  })
  return { status: result.status, stdout: result.stdout }
}

function gitText(root: string, args: readonly string[]): string | undefined {
  const result = git(root, args)
  if (result.status !== 0) return undefined
  return result.stdout.toString('utf8')
}

function splitNul(output: Buffer): string[] | undefined {
  const paths: string[] = []
  let start = 0
  for (let end = 0; end < output.length; end += 1) {
    if (output[end] !== 0) continue
    if (end > start) {
      try {
        paths.push(new TextDecoder('utf-8', { fatal: true }).decode(output.subarray(start, end)))
      } catch {
        return undefined
      }
    }
    start = end + 1
  }
  if (start !== output.length) return undefined
  return paths
}

function isZero(oid: string): boolean {
  return ZERO_OID.test(oid)
}

function isTagRef(ref: string): boolean {
  return ref.startsWith('refs/tags/')
}

function commitExists(root: string, oid: string): boolean {
  const result = git(root, ['rev-parse', '--verify', '--quiet', '--end-of-options', `${oid}^{commit}`])
  return result.status === 0 && result.stdout.toString('utf8').trim() !== ''
}

function diffPaths(root: string, from: string, to: string): string[] | undefined {
  const result = git(root, [
    'diff',
    '--no-ext-diff',
    '--no-textconv',
    '--no-renames',
    '--ignore-submodules=none',
    '--name-only',
    '-z',
    from,
    to,
    '--',
  ])
  if (result.status !== 0) return undefined
  return splitNul(result.stdout)
}

function commitPaths(root: string, commit: string): string[] | undefined {
  const result = git(root, [
    'diff-tree',
    '--root',
    '--no-commit-id',
    '--name-only',
    '-r',
    '-z',
    '--no-renames',
    '-m',
    commit,
  ])
  if (result.status !== 0) return undefined
  return splitNul(result.stdout)
}

function documentationOnly(paths: readonly string[]): boolean {
  return paths.every(path => isDocumentation(path))
}

/**
 * Parse Git pre-push stdin.
 * @param input - Hook stdin.
 * @returns Parsed updates, or `undefined` when any line is malformed.
 */
export function parsePrePushUpdates(input: string): PrePushUpdate[] | undefined {
  const lines = input.split(/\r?\n/u).map(line => line.trim()).filter(line => line !== '')
  const updates: PrePushUpdate[] = []
  for (const line of lines) {
    const fields = line.split(/\s+/u)
    if (fields.length !== 4) return undefined
    const [localRef, localOid, remoteRef, remoteOid] = fields
    if (localRef === undefined || localOid === undefined || remoteRef === undefined || remoteOid === undefined) return undefined
    if (!OID.test(localOid) || !OID.test(remoteOid)) return undefined
    updates.push({ localRef, localOid, remoteRef, remoteOid })
  }
  return updates
}

type RefClass = 'deletion' | 'documentation' | 'typecheck'

function classifyExisting(root: string, update: PrePushUpdate): RefClass {
  if (!commitExists(root, update.remoteOid) || !commitExists(root, update.localOid)) return 'typecheck'
  const paths = diffPaths(root, update.remoteOid, update.localOid)
  if (paths === undefined) return 'typecheck'
  return documentationOnly(paths) ? 'documentation' : 'typecheck'
}


function configuredRemoteHasRefs(root: string, remote: string): boolean {
  const remotes = gitText(root, ['remote'])
  if (remotes === undefined) return false
  if (!remotes.split(/\r?\n/u).map(line => line.trim()).includes(remote)) return false
  const refs = gitText(root, ['for-each-ref', '--format=%(refname)', `refs/remotes/${remote}/`])
  return refs !== undefined && refs.trim() !== ''
}

function classifyNewBranch(root: string, update: PrePushUpdate, remote: string | undefined): RefClass {
  if (remote === undefined || remote === '' || remote.startsWith('-')) return 'typecheck'
  if (!configuredRemoteHasRefs(root, remote)) return 'typecheck'
  if (!commitExists(root, update.localOid)) return 'typecheck'
  const listed = gitText(root, ['rev-list', update.localOid, '--not', `--remotes=${remote}`])
  if (listed === undefined) return 'typecheck'
  const commits = listed.split(/\r?\n/u).map(line => line.trim()).filter(line => line !== '')
  if (commits.length === 0) return 'typecheck'
  const paths: string[] = []
  for (const commit of commits) {
    const changed = commitPaths(root, commit)
    if (changed === undefined) return 'typecheck'
    paths.push(...changed)
  }
  return documentationOnly(paths) ? 'documentation' : 'typecheck'
}

function classifyUpdate(root: string, update: PrePushUpdate, remote: string | undefined): RefClass {
  if (isZero(update.localOid)) return 'deletion'
  if (isTagRef(update.localRef) || isTagRef(update.remoteRef)) return 'typecheck'
  if (isZero(update.remoteOid)) return classifyNewBranch(root, update, remote)
  return classifyExisting(root, update)
}

/**
 * Decide whether the pushed refs require typecheck.
 * @param root - Repository root.
 * @param input - Pre-push stdin.
 * @param remote - Remote name Git passed to the hook.
 * @param env - Environment; `DSH_PRE_PUSH_TYPECHECK=1` forces typecheck.
 * @returns Whether to run typecheck and the message to print when skipping.
 */
export function decidePrePushTypecheck(
  root: string,
  input: string,
  remote: string | undefined,
  env: NodeJS.ProcessEnv = process.env,
): PrePushDecision {
  if (env.DSH_PRE_PUSH_TYPECHECK === '1') {
    return { run: true, message: 'pre-push: running typecheck because DSH_PRE_PUSH_TYPECHECK=1' }
  }
  const updates = parsePrePushUpdates(input)
  if (updates === undefined || updates.length === 0) {
    return { run: true, message: 'pre-push: running typecheck because the pushed refs could not be classified' }
  }
  const classes = updates.map(update => classifyUpdate(root, update, remote))
  if (classes.some(kind => kind === 'typecheck')) {
    return { run: true, message: 'pre-push: running typecheck' }
  }
  if (classes.every(kind => kind === 'deletion')) {
    return {
      run: false,
      message: 'pre-push: skipped typecheck because the push only deletes remote refs (set DSH_PRE_PUSH_TYPECHECK=1 to force it)',
    }
  }
  return {
    run: false,
    message: 'pre-push: skipped typecheck because every pushed ref changes documentation only (set DSH_PRE_PUSH_TYPECHECK=1 to force it)',
  }
}

function runTypecheck(root: string): number {
  const [command, ...prefix] = pnpmCommand()
  const result = spawnSync(command, [...prefix, 'run', 'typecheck'], {
    cwd: root,
    stdio: 'inherit',
    env: process.env,
  })
  if (result.error !== undefined) {
    process.stderr.write(`pre-push: failed to start typecheck: ${result.error.message}\n`)
    return 1
  }
  return result.status ?? 1
}

function readStdin(): string {
  try {
    return readFileSync(0, 'utf8')
  } catch {
    return ''
  }
}

function main(): number {
  const root = resolve(import.meta.dirname, '..')
  const remote = process.argv[2]
  let decision: PrePushDecision
  try {
    decision = decidePrePushTypecheck(root, readStdin(), remote, process.env)
  } catch {
    decision = { run: true, message: 'pre-push: running typecheck because the pushed refs could not be classified' }
  }
  if (!decision.run) {
    process.stdout.write(`${decision.message}\n`)
    return 0
  }
  return runTypecheck(root)
}

if (import.meta.main) process.exitCode = main()
