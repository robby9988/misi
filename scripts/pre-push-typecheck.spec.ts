/** Real-Git regressions for the pre-push typecheck skip decision. */

import { execFileSync } from 'node:child_process'
import { mkdirSync, mkdtempSync, rmSync, writeFileSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { dirname, join } from 'node:path'
import { afterEach, describe, expect, it } from 'vitest'
import { decidePrePushTypecheck, parsePrePushUpdates } from './pre-push-typecheck.ts'

const roots: string[] = []
const ZERO = '0'.repeat(40)

afterEach(() => {
  for (const root of roots.splice(0)) rmSync(root, { recursive: true, force: true })
})

function git(cwd: string, args: string[]): string {
  return execFileSync('git', ['-C', cwd, ...args], {
    encoding: 'utf8',
    env: { ...process.env, GIT_OPTIONAL_LOCKS: '0', LANG: 'C', LC_ALL: 'C' },
    stdio: ['ignore', 'pipe', 'pipe'],
  }).trim()
}

function write(root: string, path: string, content: string): void {
  mkdirSync(dirname(join(root, path)), { recursive: true })
  writeFileSync(join(root, path), content)
}

function commit(root: string, path: string, content: string): string {
  write(root, path, content)
  git(root, ['add', '--all'])
  git(root, ['commit', '-m', 'fixture'])
  return git(root, ['rev-parse', 'HEAD'])
}

interface Fixture {
  readonly root: string
  readonly base: string
}

function fixture(): Fixture {
  const container = mkdtempSync(join(tmpdir(), 'pre-push-typecheck-'))
  roots.push(container)
  const remote = join(container, 'remote.git')
  const root = join(container, 'work')
  mkdirSync(remote)
  mkdirSync(root)
  git(remote, ['init', '--bare'])
  git(root, ['init', '-b', 'master'])
  git(root, ['config', 'user.email', 'fixture@example.com'])
  git(root, ['config', 'user.name', 'fixture'])
  git(root, ['remote', 'add', 'origin', remote])
  const base = commit(root, 'README.md', 'base\n')
  git(root, ['push', '-u', 'origin', 'master'])
  return { root, base }
}

function line(localRef: string, localOid: string, remoteRef: string, remoteOid: string): string {
  return `${localRef} ${localOid} ${remoteRef} ${remoteOid}\n`
}

describe('pre-push typecheck decision', () => {
  it('skips typecheck for a documentation-only push to an existing branch', () => {
    const { root, base } = fixture()
    const head = commit(root, 'docs/guide.md', 'docs\n')
    const decision = decidePrePushTypecheck(root, line('refs/heads/master', head, 'refs/heads/master', base), 'origin', {})
    expect(decision.run).toBe(false)
    expect(decision.message).toContain('skipped typecheck')
    expect(decision.message).toContain('documentation only')
  })

  it('runs typecheck when a push mixes documentation and code', () => {
    const { root, base } = fixture()
    commit(root, 'docs/guide.md', 'docs\n')
    const head = commit(root, 'src/index.ts', 'export const value = 1\n')
    const decision = decidePrePushTypecheck(root, line('refs/heads/master', head, 'refs/heads/master', base), 'origin', {})
    expect(decision.run).toBe(true)
  })

  it('skips typecheck for a new remote branch whose new commits are documentation only', () => {
    const { root } = fixture()
    git(root, ['checkout', '-b', 'docs-branch'])
    const head = commit(root, 'notes.zh.md', '笔记\n')
    const decision = decidePrePushTypecheck(root, line('refs/heads/docs-branch', head, 'refs/heads/docs-branch', ZERO), 'origin', {})
    expect(decision.run).toBe(false)
    expect(decision.message).toContain('documentation only')
  })

  it('runs typecheck for a new remote branch that adds code', () => {
    const { root } = fixture()
    git(root, ['checkout', '-b', 'code-branch'])
    const head = commit(root, 'src/index.ts', 'export const value = 1\n')
    const decision = decidePrePushTypecheck(root, line('refs/heads/code-branch', head, 'refs/heads/code-branch', ZERO), 'origin', {})
    expect(decision.run).toBe(true)
  })

  it('runs typecheck for a new remote branch with no commits beyond the remote', () => {
    const { root, base } = fixture()
    const decision = decidePrePushTypecheck(root, line('refs/heads/copy', base, 'refs/heads/copy', ZERO), 'origin', {})
    expect(decision.run).toBe(true)
  })

  it('runs typecheck for a new remote branch when the remote name is missing', () => {
    const { root } = fixture()
    git(root, ['checkout', '-b', 'docs-branch'])
    const head = commit(root, 'docs/guide.md', 'docs\n')
    const decision = decidePrePushTypecheck(root, line('refs/heads/docs-branch', head, 'refs/heads/docs-branch', ZERO), undefined, {})
    expect(decision.run).toBe(true)
  })

  it('skips typecheck when every pushed ref is a deletion', () => {
    const { root, base } = fixture()
    const decision = decidePrePushTypecheck(root, line('(delete)', ZERO, 'refs/heads/master', base), 'origin', {})
    expect(decision.run).toBe(false)
    expect(decision.message).toContain('only deletes remote refs')
  })

  it('runs typecheck when a deletion is pushed together with a code update', () => {
    const { root, base } = fixture()
    const head = commit(root, 'src/index.ts', 'export const value = 1\n')
    const input = line('(delete)', ZERO, 'refs/heads/old', base) + line('refs/heads/master', head, 'refs/heads/master', base)
    expect(decidePrePushTypecheck(root, input, 'origin', {}).run).toBe(true)
  })

  it('runs typecheck for malformed, empty, or unknown ref input', () => {
    const { root } = fixture()
    expect(decidePrePushTypecheck(root, '', 'origin', {}).run).toBe(true)
    expect(decidePrePushTypecheck(root, 'not a ref line\n', 'origin', {}).run).toBe(true)
    expect(parsePrePushUpdates('refs/heads/master deadbeef refs/heads/master ' + ZERO)).toBeUndefined()
    const missing = 'f'.repeat(40)
    expect(decidePrePushTypecheck(root, line('refs/heads/master', missing, 'refs/heads/master', missing), 'origin', {}).run).toBe(true)
  })

  it('runs typecheck for tag pushes even when the tagged commit is documentation only', () => {
    const { root, base } = fixture()
    const head = commit(root, 'docs/guide.md', 'docs\n')
    const decision = decidePrePushTypecheck(root, line('refs/tags/v1', head, 'refs/tags/v1', ZERO), 'origin', {})
    expect(decision.run).toBe(true)
    expect(base).toHaveLength(40)
  })


  it('runs typecheck for a new branch when the remote argument is a URL rather than a configured remote', () => {
    const { root } = fixture()
    git(root, ['checkout', '-b', 'docs-branch'])
    const head = commit(root, 'docs/guide.md', 'docs\n')
    const decision = decidePrePushTypecheck(
      root,
      line('refs/heads/docs-branch', head, 'refs/heads/docs-branch', ZERO),
      '/tmp/not-a-configured-remote',
      {},
    )
    expect(decision.run).toBe(true)
  })

  it('runs typecheck when DSH_PRE_PUSH_TYPECHECK=1 overrides a documentation-only push', () => {
    const { root, base } = fixture()
    const head = commit(root, 'docs/guide.md', 'docs\n')
    const decision = decidePrePushTypecheck(
      root,
      line('refs/heads/master', head, 'refs/heads/master', base),
      'origin',
      { DSH_PRE_PUSH_TYPECHECK: '1' },
    )
    expect(decision.run).toBe(true)
    expect(decision.message).toContain('DSH_PRE_PUSH_TYPECHECK=1')
  })

  it('treats package manifests and translation-unrelated yaml as code', () => {
    const { root, base } = fixture()
    const head = commit(root, 'package.json', '{\n  "name": "fixture"\n}\n')
    expect(decidePrePushTypecheck(root, line('refs/heads/master', head, 'refs/heads/master', base), 'origin', {}).run).toBe(true)
  })
})
