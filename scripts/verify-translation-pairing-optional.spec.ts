/** End-to-end coverage for optional-translation internal notes in the pairing gate CLI. */

import { spawnSync } from 'node:child_process'
import { cpSync, mkdirSync, mkdtempSync, rmSync, symlinkSync, writeFileSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { dirname, join, resolve } from 'node:path'
import { afterEach, describe, expect, it } from 'vitest'

const repoRoot = resolve(import.meta.dirname, '..')
const roots: string[] = []

afterEach(() => {
  for (const root of roots.splice(0)) rmSync(root, { recursive: true, force: true })
})

interface Run {
  status: number | null
  output: string
}

/** Copy the pairing scripts into an isolated fixture root so the CLI scans only fixture documents. */
function fixture(): string {
  const root = mkdtempSync(join(tmpdir(), 'dsh-optional-translation-'))
  roots.push(root)
  cpSync(join(repoRoot, 'scripts'), join(root, 'scripts'), {
    recursive: true,
    filter: source => !source.endsWith('.spec.ts'),
  })
  symlinkSync(join(repoRoot, 'node_modules'), join(root, 'node_modules'), 'junction')
  return root
}

function write(root: string, file: string, content: string): void {
  mkdirSync(dirname(join(root, file)), { recursive: true })
  writeFileSync(join(root, file), content)
}

function run(root: string, args: string[] = []): Run {
  const result = spawnSync(process.execPath, ['--import', 'tsx', 'scripts/verify-translation-pairing.ts', ...args], {
    cwd: root,
    encoding: 'utf8',
  })
  return { status: result.status, output: `${result.stdout}${result.stderr}` }
}

const NOTE = '.agents/notes/proposed/process/2099-01-01-example.md'
const NOTE_ZH = '.agents/notes/proposed/process/2099-01-01-example.zh.md'
const NOTE_NAME = '2099-01-01-example'

function noteBody(title: string, switcher?: string): string {
  return [`# Agent Note: ${title}`, '', 'Status: proposed', '', ...(switcher === undefined ? [] : [switcher, '']), '## Problem', '', `${title} body.`, ''].join('\n')
}

/** Write a complete, recorded external pair by letting the CLI record it. */
function writeGuidePair(root: string): void {
  write(root, 'docs/guide.md', '# Guide\n\nEnglish | [中文](guide.zh.md)\n\n## Usage\n\nBody.\n')
  write(root, 'docs/guide.zh.md', '# 指南\n\n[English](guide.md) | 中文\n\n## Usage\n\n正文。\n')
  const recorded = run(root, ['--write', 'docs/guide.md'])
  expect(recorded.status, recorded.output).toBe(0)
}

describe('optional translation for internal notes', { timeout: 60_000 }, () => {
  it('passes an English-only internal note', () => {
    const root = fixture()
    write(root, NOTE, noteBody('Example'))
    const result = run(root)
    expect(result.status, result.output).toBe(0)
    expect(run(root, ['--list']).output).toContain(`optional    ${NOTE}`)
  })

  it('passes a Chinese-only internal note', () => {
    const root = fixture()
    write(root, NOTE_ZH, noteBody('示例'))
    const result = run(root)
    expect(result.status, result.output).toBe(0)
    expect(run(root, ['--list']).output).toContain(`optional    ${NOTE_ZH}`)
  })

  it('passes a named check of a single-language internal note', () => {
    const root = fixture()
    write(root, NOTE, noteBody('Example'))
    const result = run(root, [NOTE])
    expect(result.status, result.output).toBe(0)
  })

  it('still validates an existing paired internal note and rejects drift', () => {
    const root = fixture()
    write(root, NOTE, noteBody('Example', `English | [中文](${NOTE_NAME}.zh.md)`))
    write(root, NOTE_ZH, noteBody('示例', `[English](${NOTE_NAME}.md) | 中文`))
    const recorded = run(root, ['--write', NOTE])
    expect(recorded.status, recorded.output).toBe(0)
    const clean = run(root)
    expect(clean.status, clean.output).toBe(0)
    expect(run(root, ['--list']).output).toContain(`ok          ${NOTE}`)

    write(root, NOTE, noteBody('Example changed', `English | [中文](${NOTE_NAME}.zh.md)`))
    const stale = run(root)
    expect(stale.status, stale.output).toBe(1)
    expect(stale.output).toContain('out of sync')
  })

  it('rejects an internal note whose pair is missing its consistency record', () => {
    const root = fixture()
    write(root, NOTE, noteBody('Example'))
    write(root, NOTE_ZH, noteBody('示例'))
    const result = run(root)
    expect(result.status, result.output).toBe(1)
    expect(result.output).toContain('incomplete pair')
  })

  it('rejects an internal note with a lone consistency record', () => {
    const root = fixture()
    write(root, NOTE, noteBody('Example'))
    write(root, NOTE.replace(/\.md$/, '.i18n.yaml'), '/:\n  en: 0000000000000000\n  zh: 0000000000000000\n')
    const result = run(root)
    expect(result.status, result.output).toBe(1)
    expect(result.output).toContain('incomplete pair')
  })

  it('keeps excluded agent instructions inside the notes tree unpaired', () => {
    const root = fixture()
    write(root, '.agents/notes/AGENTS.md', '# Instructions\n')
    expect(run(root).status).toBe(0)
    write(root, '.agents/notes/AGENTS.zh.md', '# 说明\n')
    const result = run(root)
    expect(result.status, result.output).toBe(1)
    expect(result.output).toContain('excluded from pairing')
  })

  it('still requires external documentation to merge bilingual', () => {
    const root = fixture()
    write(root, 'docs/guide.md', '# Guide\n')
    const docs = run(root)
    expect(docs.status, docs.output).toBe(1)
    expect(docs.output).toContain('docs/guide.md: in-scope documentation must merge bilingual')

    rmSync(join(root, 'docs/guide.md'))
    write(root, 'README.md', '# Readme\n')
    const readme = run(root)
    expect(readme.status, readme.output).toBe(1)
    expect(readme.output).toContain('README.md: in-scope documentation must merge bilingual')

    rmSync(join(root, 'README.md'))
    write(root, 'packages/example/README.md', '# Package\n')
    const pkg = run(root)
    expect(pkg.status, pkg.output).toBe(1)
    expect(pkg.output).toContain('packages/example/README.md: in-scope documentation must merge bilingual')
  })

  it('still rejects an external pair without its consistency record and a stale external pair', () => {
    const root = fixture()
    writeGuidePair(root)
    const clean = run(root)
    expect(clean.status, clean.output).toBe(0)
    rmSync(join(root, 'docs/guide.i18n.yaml'))
    const missingRecord = run(root)
    expect(missingRecord.status, missingRecord.output).toBe(1)
    expect(missingRecord.output).toContain('incomplete pair')

    writeGuidePair(root)
    write(root, 'docs/guide.md', '# Guide\n\nEnglish | [中文](guide.zh.md)\n\n## Usage\n\nChanged body.\n')
    const stale = run(root)
    expect(stale.status, stale.output).toBe(1)
    expect(stale.output).toContain('out of sync')
  })

  it('lets a Chinese external document link to a single-language internal note in the language that exists', () => {
    const root = fixture()
    write(root, NOTE, noteBody('Example'))
    write(root, 'docs/guide.md', `# Guide\n\nEnglish | [中文](guide.zh.md)\n\nSee [note](../${NOTE}).\n`)
    write(root, 'docs/guide.zh.md', `# 指南\n\n[English](guide.md) | 中文\n\n参见[笔记](../${NOTE})。\n`)
    const recorded = run(root, ['--write', 'docs/guide.md'])
    expect(recorded.status, recorded.output).toBe(0)
    const result = run(root)
    expect(result.status, result.output).toBe(0)
  })

  it('still requires locale-matched links to internal notes that are paired', () => {
    const root = fixture()
    write(root, NOTE, noteBody('Example', `English | [中文](${NOTE_NAME}.zh.md)`))
    write(root, NOTE_ZH, noteBody('示例', `[English](${NOTE_NAME}.md) | 中文`))
    expect(run(root, ['--write', NOTE]).status).toBe(0)
    write(root, 'docs/guide.md', `# Guide\n\nEnglish | [中文](guide.zh.md)\n\nSee [note](../${NOTE}).\n`)
    write(root, 'docs/guide.zh.md', `# 指南\n\n[English](guide.md) | 中文\n\n参见[笔记](../${NOTE})。\n`)
    expect(run(root, ['--write', 'docs/guide.md']).status).toBe(0)
    const result = run(root)
    expect(result.status, result.output).toBe(1)
    expect(result.output).toContain('uses the wrong locale')
  })
})
