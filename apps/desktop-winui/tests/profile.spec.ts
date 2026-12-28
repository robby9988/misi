import { execFileSync } from 'node:child_process'
import { randomBytes } from 'node:crypto'
import { mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { join } from 'node:path'
import { expect, it } from 'vitest'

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
    writeFileSync(hostEntry, "process.once('message', () => process.disconnect())\n")
    if (before) {
      writeFileSync(manifest, JSON.stringify({ private: true, dsh: { profile: { bundles: before } } }))
    }
    const command = { type: 'start', profileDir, hostEntry, secret: randomBytes(32).toString('base64url') }
    execFileSync(process.execPath, [join(import.meta.dirname, '../host-bridge/launcher.mjs')], {
      input: JSON.stringify(command) + '\n',
    })
    expect(JSON.parse(readFileSync(manifest, 'utf8'))).toMatchObject({
      private: true, dsh: { profile: { bundles: after } },
    })
  } finally {
    rmSync(profileDir, { recursive: true, force: true })
  }
})
