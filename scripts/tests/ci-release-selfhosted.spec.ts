import { readFileSync } from 'node:fs'
import { load } from 'js-yaml'
import { describe, expect, it } from 'vitest'

interface Step {
  run?: string
  uses?: string
  with?: Record<string, string>
}

const source = readFileSync(new URL('../../.github/workflows/winui-package.yml', import.meta.url), 'utf8')
const workflow = load(source) as { jobs: { package: { steps: Step[] } } }
const { steps } = workflow.jobs.package

describe('Hosted Windows packaging', () => {
  it('limits the unsigned rehearsal to read-only manual dispatch', () => {
    expect(workflow).toMatchObject({
      permissions: { contents: 'read' },
      jobs: { package: { 'runs-on': 'windows-2025', defaults: { run: { shell: 'pwsh' } } } },
    })
    expect(workflow).toHaveProperty('on', { workflow_dispatch: null })
    expect(source).not.toMatch(/self-hosted|secrets\.|-Sign\b|continue-on-error|github\.repository/i)
    expect(steps[0]).toMatchObject({ uses: expect.stringMatching(/^actions\/checkout@/), with: { 'persist-credentials': false } })
  })

  it('prepares the toolchain, runtime and restored project before packaging', () => {
    let previous = -1
    for (const command of [
      'dotnet --info', 'pnpm install --frozen-lockfile', 'pnpm run build:artifacts',
      'choco install nsis -y', 'makensis /VERSION',
      'dotnet restore apps/desktop-winui/src/Misi.Native.App -r win-x64 -p:Platform=x64',
      'pnpm --dir apps/desktop-winui run prepare:target',
      '& apps/desktop-winui/packaging/build.ps1 -OutputDirectory installer -CrtDirectory $crt.FullName -MakeNsis (Get-Command makensis.exe).Source',
    ]) {
      const index = steps.findIndex(step => step.run?.split('\n').includes(command))
      expect(index, command).toBeGreaterThan(previous)
      expect(steps[index]).not.toHaveProperty('if')
      previous = index
    }
    expect(steps.find(step => step.run?.includes('choco install'))?.run).toContain('\\NSIS" >> $env:GITHUB_PATH')
    expect(steps.at(-1)).toEqual({
      uses: expect.stringMatching(/^actions\/upload-artifact@/),
      with: {
        name: 'winui-x64-unsigned',
        'if-no-files-found': 'error',
        path: 'installer/Misi-Native-x64-Setup.exe\ninstaller/sha256.json\n',
      },
    })
  })
})
