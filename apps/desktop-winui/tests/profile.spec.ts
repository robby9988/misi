import { execFileSync, spawnSync } from 'node:child_process'
import { randomBytes } from 'node:crypto'
import { mkdirSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { join } from 'node:path'
import { expect, it } from 'vitest'

const launcher = join(import.meta.dirname, '../host-bridge/launcher.mjs')

function installMemoryProfile(hostDir: string) {
  const profile = join(hostDir, 'node_modules/@deepseek-ai/dsh-memory-profile')
  mkdirSync(profile, { recursive: true })
  writeFileSync(join(profile, 'index.js'), `
    exports.parseMemoryTier = value => value
    exports.readHostMemoryInput = () => ({ measured: true })
    exports.resolveMemoryProfile = ({ measured, tierOverride }) =>
      ({ hostHeapMb: measured && tierOverride === 'low' ? 1536 : 3072 })
  `)
}

const base = '@deepseek-ai/dsh-base'
const web = '@deepseek-ai/dsh-web-app'
const desktop = '@deepseek-ai/dsh-desktop-app'

it.each([
  { before: undefined, after: [base, desktop] },
  { before: [base, web], after: [base, desktop] },
  { before: [base, desktop], after: [base, desktop] },
  { before: [base, web, 'custom'], after: [base, web, 'custom'] },
])('launches the intended profile for $before', ({ before, after }) => {
  const profileDir = mkdtempSync(join(tmpdir(), 'winui-profile-'))
  const manifest = join(profileDir, 'package.json')
  const hostEntry = join(profileDir, 'host.mjs')
  try {
    installMemoryProfile(profileDir)
    writeFileSync(hostEntry, "process.once('message', () => process.disconnect())\n")
    if (before) {
      writeFileSync(manifest, JSON.stringify({ private: true, dsh: { profile: { bundles: before } } }))
    }
    const command = { type: 'start', profileDir, hostEntry, secret: randomBytes(32).toString('base64url') }
    execFileSync(process.execPath, [launcher], {
      input: JSON.stringify(command) + '\n',
    })
    expect(JSON.parse(readFileSync(manifest, 'utf8'))).toMatchObject({
      private: true, dsh: { profile: { bundles: after } },
    })
  } finally {
    rmSync(profileDir, { recursive: true, force: true })
  }
})

it.each([
  { installed: false, override: [], expected: '--max-old-space-size=1536' },
  { installed: true, override: [], expected: '--max-old-space-size=1536' },
  { installed: true, override: ['--max-old-space-size=2048'], expected: '--max-old-space-size=2048' },
])('forwards Host heap and IPC with installed=$installed and $expected', ({ installed, override, expected }) => {
  const root = mkdtempSync(join(tmpdir(), 'winui-heap-'))
  try {
    const host = join(root, installed ? 'node_modules/@deepseek-ai/dsh-desktop-host' : 'apps/desktop-host')
    mkdirSync(join(host, 'lib'), { recursive: true })
    installMemoryProfile(host)
    writeFileSync(join(host, 'lib/index.js'), `
      require('node:fs').writeFileSync('argv.json', JSON.stringify([process.execArgv, process.env.DSH_MEMORY_TIER, process.connected]))
      process.once('message', () => process.disconnect())
    `)
    const command = {
      type: 'start', repoRoot: root, runtimeDir: root, primaryRuntime: installed ? root : '',
      profileDir: root, secret: randomBytes(32).toString('base64url'),
    }
    execFileSync(process.execPath, ['--no-warnings', ...override, launcher], {
      env: { ...process.env, DSH_MEMORY_TIER: 'low' },
      input: JSON.stringify(command) + '\n',
    })
    expect(JSON.parse(readFileSync(join(root, 'argv.json'), 'utf8'))).toEqual([['--no-warnings', expected], 'low', true])
  } finally {
    rmSync(root, { recursive: true, force: true })
  }
})

it('reports a fatal startup error if the Host memory profile is missing', () => {
  const profileDir = mkdtempSync(join(tmpdir(), 'winui-missing-'))
  try {
    const hostEntry = join(profileDir, 'host.mjs')
    writeFileSync(hostEntry, 'process.exit(0)')
    const missing = join(profileDir, 'node_modules/@deepseek-ai/dsh-memory-profile')
    mkdirSync(missing, { recursive: true })
    writeFileSync(join(missing, 'package.json'), JSON.stringify({ exports: './missing.js' }))
    const command = { type: 'start', hostEntry, profileDir, secret: randomBytes(32).toString('base64url') }
    const result = spawnSync(process.execPath, [launcher], { input: JSON.stringify(command) + '\n', encoding: 'utf8' })
    expect(result.status).toBe(1)
    expect(JSON.parse(result.stdout)).toMatchObject({ type: 'fatal' })
    expect(result.stdout).toContain('heap limit')
  } finally {
    rmSync(profileDir, { recursive: true, force: true })
  }
})
