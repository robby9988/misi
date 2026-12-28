import { execFileSync } from 'node:child_process'
import { cpSync, mkdirSync, mkdtempSync, rmSync, symlinkSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { join } from 'node:path'
import { expect, it } from 'vitest'

it.runIf(process.platform === 'win32')('rejects junctions and accepts their materialized contents', () => {
  const root = mkdtempSync(join(tmpdir(), 'winui-target-'))
  const source = join(root, 'source')
  const target = join(root, 'target')
  const verify = (path: string) => execFileSync('pwsh.exe', ['-NoProfile', '-File',
    join(import.meta.dirname, '../packaging/scripts/verify-target.ps1'), path], { stdio: 'pipe' })
  try {
    mkdirSync(source)
    mkdirSync(join(root, 'package'))
    symlinkSync(join(root, 'package'), join(source, 'dependency'), 'junction')
    expect(() => verify(source)).toThrow(/Linked input/u)
    cpSync(source, target, { recursive: true, dereference: true })
    verify(target)
  } finally {
    rmSync(root, { recursive: true, force: true })
  }
})
