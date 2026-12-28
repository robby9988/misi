/** Optional Windows overlays must reach the active adaptive preset in the real Web layer stack. */
import { fileURLToPath } from 'node:url'
import type { EntryOptions, JsExpr } from '@deepseek-ai/cordis-plugin-loader'
import { evaluate } from '@deepseek-ai/cordis-plugin-loader'
import { composeEntries, loadOverlayPatches } from '@deepseek-ai/dsh-app-boot'
import type { PresetDefinition } from '@deepseek-ai/dsh-agent-preset-registry'
import { describe, expect, it } from 'vitest'

const root = new URL('../../../../../../', import.meta.url)
const load = (path: string) => loadOverlayPatches('Windows overlay composition', fileURLToPath(new URL(path, root)))
const base = load('packages/bundle/base/cordis.patch.yml')
const web = [
  'cordis.patch.yml', 'presets/adaptive.patch.yml', 'presets/standard.patch.yml', 'presets/ptc.patch.yml',
  'presets/minimal.patch.yml', 'presets/cordis.patch.yml',
].map(path => load(`packages/bundle/web-app/${path}`))
const defaults = composeEntries([base, ...web])

function adaptive(rows: EntryOptions[]): PresetDefinition {
  const row = rows.find(entry => entry.id === 'preset-adaptive')
  if (row === undefined) throw new Error('The shipped Web profile must declare adaptive')
  return row.config as PresetDefinition
}

function enabled(row: { disabled?: EntryOptions['disabled'] | JsExpr }, platform: string): boolean {
  const disabled = row.disabled
  return !Boolean(typeof disabled === 'object' && disabled !== null
    ? evaluate({ process: { platform } }, disabled.__jsExpr)
    : disabled)
}

/** Plugin ids in declaration order, including group children. */
function pluginIds(rows: PresetDefinition['plugins']): string[] {
  return rows.flatMap(row => [
    row.id ?? '',
    ...(row.group === true && Array.isArray(row.config)
      ? pluginIds(row.config as PresetDefinition['plugins'])
      : []),
  ])
}

describe('Windows overlays over the shipped Web profile', () => {
  it.each(['windows-automation', 'mcp-pwsh'])('%s replaces the active pwsh tool and preserves every other adaptive row', (name) => {
    const warnings: string[] = []
    const rows = composeEntries([
      base, ...web, load(`apps/cli/config/examples/${name}.cordis.yml`),
    ], warning => warnings.push(warning))
    expect(warnings).toEqual([])

    const preset = adaptive(rows)
    const expected = structuredClone(adaptive(defaults))
    const pwsh = expected.plugins.find(row => row.id === 'tool-pwsh')!
    pwsh.name = '@deepseek-ai/dsh-tool-pwsh-persistent'
    pwsh.config = {
      backendType: name,
      ...name === 'windows-automation' ? { pipeFallback: true, enableSudo: false } : {},
      eventDrivenReadiness: true,
    }
    // A changed upstream adaptive definition requires refreshing the explicit
    // complete override; the Include dialect has no nested config merge.
    expect(pluginIds(preset.plugins)).toEqual(pluginIds(adaptive(defaults).plugins))
    expect(preset).toEqual(expected)
    expect(rows.filter(row => row.id?.startsWith('preset-') && row.id !== 'preset-adaptive'))
      .toEqual(defaults.filter(row => row.id?.startsWith('preset-') && row.id !== 'preset-adaptive'))

    const shellTools = preset.plugins.filter(row => /dsh-tool-(?:pwsh|bash)(?:-persistent)?$/.test(row.name))
    expect(shellTools.filter(row => enabled(row, 'win32')))
      .toMatchObject([{ id: 'tool-pwsh', name: '@deepseek-ai/dsh-tool-pwsh-persistent', config: { backendType: name } }])
    expect(shellTools.filter(row => enabled(row, 'linux') && row.name === '@deepseek-ai/dsh-tool-bash')).toHaveLength(1)
    expect(shellTools.filter(row => enabled(row, 'linux') && row.name === '@deepseek-ai/dsh-tool-pwsh-persistent')).toEqual([])

    expect(rows.filter(row => row.name === '@deepseek-ai/dsh-terminal' && enabled(row, 'win32'))).toHaveLength(1)
    expect(rows.filter(row => row.name === '@deepseek-ai/dsh-terminal-bash' && enabled(row, 'win32')))
      .toMatchObject([{ config: { backendType: name, shellDialect: 'pwsh' } }])
    expect(rows.filter(row => row.name === '@deepseek-ai/dsh-tool-pwsh-persistent')).toEqual([])
    expect(rows.find(row => row.id === 'tool-pwsh')?.disabled).toBe(true)
    expect(rows.find(row => row.id === 'tool-fs')?.disabled).toBe(true)

    // The retained host PowerShell executor supplies the sandboxed ctx.shell
    // used by the explicit pre-allocation pipe fallback.
    const shell = rows.find(row => row.id === 'pwsh-sandbox')!
    expect(shell.name).toBe('@deepseek-ai/dsh-pwsh-sandbox')
    expect(enabled(shell, 'win32')).toBe(true)
    expect(enabled(rows.find(row => row.id === 'bash-sandbox')!, 'win32')).toBe(false)
    expect(rows.find(row => row.id === 'sandbox-policy')).toEqual(defaults.find(row => row.id === 'sandbox-policy'))
    expect(rows.find(row => row.id === 'approval')).toEqual(defaults.find(row => row.id === 'approval'))

    if (name === 'windows-automation') {
      expect(rows.find(row => row.id === 'fs-sandbox')?.config).toEqual({
        readCache: true, checkpoints: { enabled: true, maxTotalBytes: 1_073_741_824, maxFiles: 512 }, metadataEnabled: true,
      })
      expect(preset.plugins.find(row => row.id === 'tool-fs')?.config).toEqual({ checkpoints: true, metadata: true })
    }
  })

  it('ships Windows device-control and filesystem acceleration defaults without an overlay', () => {
    expect(adaptive(defaults).plugins.find(row => row.id === 'tool-pwsh')?.name).toBe('@deepseek-ai/dsh-tool-pwsh')
    expect(adaptive(defaults).plugins.find(row => row.id === 'tool-fs')?.config).toEqual({ checkpoints: true, metadata: true })
    expect(defaults.find(row => row.id === 'fs-sandbox')?.config).toEqual({
      readCache: true, checkpoints: { enabled: true, maxTotalBytes: 1_073_741_824, maxFiles: 512 }, metadataEnabled: true,
    })
    expect(defaults.filter(row => row.name === '@deepseek-ai/dsh-terminal')).toEqual([])
    for (const id of ['mcp-pwsh', 'device-control', 'device-win32']) {
      const row = defaults.find(entry => entry.id === id)
      expect(row, id).toBeDefined()
      expect(enabled(row!, 'win32'), `${id} on win32`).toBe(true)
      expect(enabled(row!, 'linux'), `${id} on linux`).toBe(false)
    }
    for (const id of ['windows-desktop', 'tool-device-control']) {
      const row = adaptive(defaults).plugins.find(entry => entry.id === id)
      expect(row, id).toBeDefined()
      expect(enabled(row!, 'win32'), `${id} on win32`).toBe(true)
      expect(enabled(row!, 'linux'), `${id} on linux`).toBe(false)
    }
    expect(adaptive(defaults).plugins.find(entry => entry.id === 'tool-session-control')).toBeDefined()
  })
})
