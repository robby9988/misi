import { readdirSync, readFileSync } from 'node:fs'
import { resolve } from 'node:path'
import { runInNewContext } from 'node:vm'
import * as yaml from 'js-yaml'
import { describe, expect, it } from 'vitest'
import { rustAddonFiles, rustAddons } from './rust-addons.ts'
import { BUILD_BACKED_NODE_COMPAT_VERSION } from './run-gates.ts'

const root = resolve(import.meta.dirname, '..')

describe('Hosted CI', () => {
  const ci = loadWorkflow('.github/workflows/ci.yml')

  it('runs the Host and WinUI gates on master pushes, PRs and manual dispatch', () => {
    expect(ci.on).toEqual({ push: { branches: ['master'] }, pull_request: null, workflow_dispatch: null })
    expect(ci.permissions).toEqual({ contents: 'read' })
    expect(workflowJob(ci, 'host')['runs-on']).toBe('ubuntu-24.04')
    expect(workflowJob(ci, 'winui')).toMatchObject({
      'runs-on': 'windows-2025', defaults: { run: { shell: 'pwsh' } },
    })
    for (const manifest of ['package.json', 'apps/cli/package.json']) {
      const pkg = JSON.parse(readFileSync(resolve(root, manifest), 'utf8')) as { engines: { node: string } }
      expect(pkg.engines.node).toBe(`^${BUILD_BACKED_NODE_COMPAT_VERSION} || >=26.13.1`)
    }
  })

  it('restricts automation to hosted builds with resolvable local calls', () => {
    const directory = resolve(root, '.github/workflows')
    const files = readdirSync(directory).filter(file => /\.ya?ml$/.test(file)).sort()
    expect(files).toEqual([
      'build-exe-for-ssh-helper.yml', 'ci.yml', 'node-addon-system.yml', 'publish-ssh-helper.yml',
      'windows-process-native.yml', 'winui-package.yml',
    ])
    for (const file of files) {
      const source = readFileSync(resolve(directory, file), 'utf8')
      expect(source).not.toMatch(/self-hosted|blacksmith-|dsh-(?:linux|windows|win-ci)|secrets\.|robby9988\/deepseek-harness/i)
      for (const match of source.matchAll(/\.github\/workflows\/([\w-]+\.ya?ml)/g)) expect(files).toContain(match[1])
    }
  })

  it.each([
    ['host', [
      'build:check', 'typecheck', 'verify-cordis-config', 'verify-tsconfig-paths', 'verify-package-dependencies',
      'verify-product-use', 'constraints', 'verify-default-product-isolation', 'verify-no-unknown-casts',
      'verify-third-party-notices', 'rescope-vendor:check', 'test:docs', 'doc-sync', 'website:build',
    ].map(script => 'pnpm run ' + script)],
    ['winui', [
      'dotnet build apps/desktop-winui/Misi.Native.sln -c Release -p:Platform=x64',
      'dotnet test apps/desktop-winui/src/Misi.Native.Tests -c Release',
      'node apps/desktop-winui/tools/parity/generate.mjs --check',
      'node apps/desktop-winui/tools/parity/check.mjs',
      'node apps/desktop-winui/packaging/rpc-smoke.mjs',
    ]],
  ] as const)('requires %s checks after the matching Host build', (name, commands) => {
    const job = workflowJob(ci, name)
    expect(job).not.toHaveProperty('if')
    expect(job).not.toHaveProperty('continue-on-error')
    if (!Array.isArray(job.steps)) throw new Error('Missing steps')
    const steps = job.steps.filter(isRecord)
    expect(steps).toContainEqual(expect.objectContaining({
      uses: expect.stringMatching(/^actions\/setup-node@/),
      with: expect.objectContaining({ 'node-version': BUILD_BACKED_NODE_COMPAT_VERSION }),
    }))
    let previous = -1
    for (const command of ['pnpm install --frozen-lockfile', 'pnpm run build:artifacts', ...commands]) {
      const index = steps.findIndex(step => step.run === command)
      expect(index, command).toBeGreaterThan(previous)
      expect(steps[index]).not.toHaveProperty('if')
      expect(steps[index]).not.toHaveProperty('continue-on-error')
      previous = index
    }
  })

  it('splits both Wine TypeScript faces and retains their aggregate heap budgets', () => {
    const wineGates = readFileSync(resolve(root, 'scripts/wine-windows-gates.sh'), 'utf8')

    const references = wineGates.indexOf(
      'wine_node "$scratch/logs/host-references.log" --import tsx/esm scripts/compile-referenced-projects.ts host',
    )
    const aggregate = wineGates.indexOf(
      'wine_node "$scratch/logs/host-tsc.log" --max-old-space-size=8192 "$tsc_js" -p tsconfig.host.json --pretty false',
    )
    const metadata = wineGates.indexOf('wine_node "$scratch/logs/host-typert.log" --import tsx/esm scripts/generate-typert.ts')
    expect(metadata).toBeGreaterThan(-1)
    expect(references).toBeGreaterThan(metadata)
    expect(aggregate).toBeGreaterThan(references)
    expect(wineGates).not.toContain('-b tsconfig.host.json')
    const clientReferences = wineGates.indexOf('wine_node "$scratch/logs/client-references.log" --import tsx/esm scripts/compile-referenced-projects.ts client')
    const clientAggregate = wineGates.indexOf('wine_node "$scratch/logs/client-tsc.log" --max-old-space-size=8192 "$tsc_js" -p tsconfig.client.json --pretty false')
    expect(clientReferences).toBeGreaterThan(aggregate)
    expect(clientAggregate).toBeGreaterThan(clientReferences)
    expect(wineGates).not.toContain('-b tsconfig.client.json')
    expect(wineGates).toContain('  "$scratch/logs/client-references.log" \\')
  })

  it('builds and loads each Windows native artifact on a matching host before uploading', () => {
    const workflow = loadWorkflow('.github/workflows/windows-process-native.yml')
    expect(workflow.on).toEqual({ workflow_dispatch: null })
    expect(workflow.permissions).toEqual({ contents: 'read' })
    const build = workflowJob(workflow, 'build')
    expect(build['runs-on']).toBe('${{ matrix.runner }}')
    expect(build.strategy).toEqual({
      'fail-fast': false,
      matrix: { include: [
        { runner: 'windows-2025', arch: 'x64', target: 'x86_64-pc-windows-msvc' },
        { runner: 'windows-11-arm', arch: 'arm64', target: 'aarch64-pc-windows-msvc' },
      ] },
    })
    if (!Array.isArray(build.steps)) throw new TypeError('native build must define steps')
    const steps = build.steps.filter(isRecord)
    const buildIndex = steps.findIndex(step => step.name === 'Build Windows Job owner')
    const verifyIndex = steps.findIndex(step => step.name === 'Verify Windows Job owner bytes')
    const loadIndex = steps.findIndex(step => step.name === 'Load Windows Job owner and probe Job support')
    const uploadIndex = steps.findIndex(step => step.uses === 'actions/upload-artifact@v7.0.1')
    expect(buildIndex).toBeGreaterThan(-1)
    expect(verifyIndex).toBeGreaterThan(buildIndex)
    expect(loadIndex).toBeGreaterThan(verifyIndex)
    expect(uploadIndex).toBeGreaterThan(loadIndex)
    expect(steps[verifyIndex]?.run).toContain('--check --arch ${{ matrix.arch }} --target ${{ matrix.target }}')
    expect(steps[loadIndex]?.run).toContain('.probeJobSupport()')
    expect(steps[loadIndex]?.run).toContain("process.arch !== '${{ matrix.arch }}'")
    expect(steps[uploadIndex]?.with).toMatchObject({
      name: 'windows-process-native-${{ matrix.arch }}',
      path: 'packages/subprocess/win32-process/native/prebuilds/win32-${{ matrix.arch }}/*',
      'if-no-files-found': 'error',
    })
    const rustBuild = steps.findIndex(step => step.run === 'node scripts/build-rust-addons.ts')
    const rustUpload = steps.findIndex(step => isRecord(step.with) && step.with.name === 'windows-rust-addons-x64')
    expect(rustBuild).toBeGreaterThan(-1)
    expect(rustUpload).toBeGreaterThan(rustBuild)
    expect(steps[rustBuild]?.if).toBe("matrix.arch == 'x64'")
    const files = rustAddons.flatMap(addon => rustAddonFiles(addon).map(file => `${addon.directory}/${file}`))
    expect(steps[rustUpload]).toMatchObject({
      if: "matrix.arch == 'x64'", uses: 'actions/upload-artifact@v7.0.1',
      with: { path: files.join('\n') + '\n', 'if-no-files-found': 'error' },
    })
    for (const step of steps) expect(step).not.toHaveProperty('continue-on-error', true)
  })

  it('requires SSH helper acceptance before uploading artifacts or publishing', () => {
    const workflow = loadWorkflow('.github/workflows/build-exe-for-ssh-helper.yml')
    const build = workflowJob(workflow, 'build')
    if (!Array.isArray(build.steps)) throw new Error('SSH build must define its verification steps')
    const steps = build.steps.filter(isRecord)
    const artifact = steps.findIndex(step => String(step.run).includes('scripts/verify-ssh-helper-artifact.ts'))
    const transport = steps.findIndex(step => String(step.run).includes('scripts/verify-ssh-helper-ssh.ts'))
    const landlock = steps.findIndex(step => String(step.run).includes('--backend=landlock-run'))
    const upload = steps.findIndex(step => String(step.uses).startsWith('actions/upload-artifact@'))
    expect(artifact).toBeGreaterThan(-1)
    expect(landlock).toBeGreaterThan(artifact)
    expect(transport).toBeGreaterThan(artifact)
    expect(upload).toBeGreaterThan(transport)
    for (const index of [artifact, transport, landlock, upload]) expect(steps[index]).not.toHaveProperty('continue-on-error', true)
    const publish = loadWorkflow('.github/workflows/publish-ssh-helper.yml')
    expect(publish.permissions).toEqual({ contents: 'read' })
    expect(workflowJob(publish, 'build')).toMatchObject({ needs: 'validate', with: { release: true } })
    const verify = workflowJob(publish, 'verify')
    expect(verify.needs).toEqual(['validate', 'build'])
    expect(verify).not.toHaveProperty('if')
    expect(verify).not.toHaveProperty('permissions')
    if (!Array.isArray(verify.steps)) throw new Error('Release verification must define steps')
    const verification = verify.steps.findIndex(step => isRecord(step) && String(step.run).includes('scripts/ssh-helper/release.ts'))
    const checksums = verify.steps.findIndex(step => isRecord(step) && String(step.uses).startsWith('actions/upload-artifact@'))
    expect(verification).toBeGreaterThan(-1)
    expect(checksums).toBeGreaterThan(verification)
    expect(verify.steps[verification]).not.toHaveProperty('continue-on-error', true)
    const publication = workflowJob(publish, 'publish')
    expect(publication).toMatchObject({ if: 'inputs.publish', needs: ['validate', 'verify'], permissions: { contents: 'write' } })
    for (const requested of [false, true]) {
      expect(runInNewContext(String(publication.if), { inputs: { publish: requested } }, { timeout: 1000 })).toBe(requested)
    }
  })

  it('validates any ref by default but refuses publication without the matching SSH release tag', () => {
    const workflow = loadWorkflow('.github/workflows/publish-ssh-helper.yml')
    if (!isRecord(workflow.on)) throw new Error('SSH release must define triggers')
    expect(Object.keys(workflow.on)).toEqual(['workflow_dispatch'])
    expect(workflowEvent(workflow, 'workflow_dispatch').inputs).toMatchObject({ publish: { type: 'boolean', default: false } })
    const validate = workflowJob(workflow, 'validate')
    expect(validate.steps).toContainEqual(expect.objectContaining({ id: 'source', env: { PUBLISH: '${{ inputs.publish }}' } }))
    const source = nodeStepSource(validate, 'source')
    const evaluate = (publish: boolean, type: string, name: string): string => {
      let output = ''
      runInNewContext(source, {
        process: { env: { PUBLISH: String(publish), GITHUB_REF_TYPE: type, GITHUB_REF_NAME: name, GITHUB_OUTPUT: 'output' } },
        readFileSync: () => JSON.stringify({ version: '1.2.3' }),
        execFileSync: () => `${'a'.repeat(40)}\n`,
        appendFileSync: (_path: string, text: string) => { output += text },
      }, { timeout: 1000 })
      return output
    }
    const expected = `version=1.2.3\ncommit=${'a'.repeat(40)}\n`
    expect(evaluate(false, 'branch', 'worktree/helper')).toBe(expected)
    expect(evaluate(false, 'tag', 'arbitrary-tag')).toBe(expected)
    expect(evaluate(true, 'tag', 'dsh-v1.2.3')).toBe(expected)
    for (const [type, name] of [['branch', 'dsh-v1.2.3'], ['tag', 'dsh-v1.2.2'], ['tag', 'python-v1.2.3']] as const) {
      expect(() => evaluate(true, type, name)).toThrow('Publication requires the matching dsh-v<version> tag')
    }
  })

  it('validates the SSH native matrix before allocating runners', () => {
    const plan = workflowJob(loadWorkflow('.github/workflows/build-exe-for-ssh-helper.yml'), 'plan')
    const source = nodeStepSource(plan, 'targets')
    const evaluate = (requested: string): unknown => {
      let output = ''
      runInNewContext(source, {
        process: { env: { REQUESTED_TARGETS: requested, GITHUB_OUTPUT: 'output' } },
        appendFileSync: (_path: string, text: string) => { output += text },
      }, { timeout: 1000 })
      return JSON.parse(output.slice('matrix='.length))
    }
    expect(evaluate('')).toHaveLength(4)
    expect(evaluate('node24-linux-arm64')).toEqual([{ target: 'node24-linux-arm64', runner: 'ubuntu-24.04-arm' }])
    for (const invalid of ['node24-linux-arm64,node24-linux-arm64', 'node24-win-x64', 'node24-linux-x64,', ' ']) {
      expect(() => evaluate(invalid)).toThrow('Invalid or duplicate')
    }
  })

  it('keeps every Vitest project process-isolated on native Windows', () => {
    const config = readFileSync(resolve(root, 'vitest.config.ts'), 'utf8')

    expect(config).not.toContain("pool: process.platform === 'win32' ? 'threads' : 'forks'")
    expect(config.match(/pool: 'forks'/g)).toHaveLength(2)
  })

  it('applies the lane test budget inside every Vitest project', () => {
    // Each inline project spreads coverageTestTimeoutOptions, the only route
    // for DSH_COVERAGE_TEST_TIMEOUT_MS into projects; the behavior itself is
    // pinned by scripts/lane-test-budget.spec.ts.
    const config = readFileSync(resolve(root, 'vitest.config.ts'), 'utf8')

    expect(config).toContain('const laneTestBudget = coverageTestTimeoutOptions(process.env[COVERAGE_TEST_TIMEOUT_ENV])')
    expect(config.match(/^ {10}\.\.\.laneTestBudget,$/gm)).toHaveLength(2)
  })
})

describe('bubblewrap preparation script', () => {
  it('pins bubblewrap to a recorded Launchpad build and excludes Ubuntu pool downloads', () => {
    const script = readFileSync(resolve(root, 'scripts/prepare-ci-bubblewrap.sh'), 'utf8')
    const url = /^readonly BUBBLEWRAP_URL="([^"]+)"$/mu.exec(script)?.[1]

    expect(url).toMatch(
      /^https:\/\/launchpad\.net\/ubuntu\/\+source\/bubblewrap\/[^/]+\/\+build\/\d+\/\+files\/bubblewrap_[^/]+_amd64\.deb$/u,
    )
    // Ubuntu removes superseded versions from its live package pool.
    expect(script).not.toMatch(/https?:\/\/[^/'"\s]+\/ubuntu(?:-ports)?\/pool\//u)
  })

  it('verifies the archive against the pinned digest', () => {
    const script = readFileSync(resolve(root, 'scripts/prepare-ci-bubblewrap.sh'), 'utf8')

    expect(script).toMatch(/^readonly BUBBLEWRAP_SHA256='[0-9a-f]{64}'$/mu)
    expect(script).toContain('acquire_verified_archive "$BUBBLEWRAP_URL" "$BUBBLEWRAP_SHA256" "$archive"')
  })
})

describe('Git hooks', () => {
  it('leaves frozen Agent Note sidecars to the archive verifier', () => {
    const lefthook = loadWorkflow('lefthook.yml')

    for (const hookName of ['pre-commit', 'pre-merge-commit']) {
      const hook = lefthook[hookName]
      if (!isRecord(hook) || !Array.isArray(hook.jobs)) {
        throw new TypeError(`lefthook must define ${hookName} jobs`)
      }
      const pairing: unknown = hook.jobs.find(
        (job: unknown) => isRecord(job) && job.name === 'translation pairing (staged records)',
      )

      expect(pairing).toMatchObject({ exclude: ['.agents/notes/archived/**'] })
    }
  })

  it('repeats the pre-commit whitespace check in CI over the pull request range, with the history that range needs', () => {
    const preCommit = loadWorkflow('lefthook.yml')['pre-commit']
    if (!isRecord(preCommit) || !Array.isArray(preCommit.jobs)) throw new TypeError('lefthook must define pre-commit jobs')
    expect(preCommit.jobs).toContainEqual({ name: 'whitespace (staged)', run: 'git diff --cached --check' })

    const { steps } = workflowJob(loadWorkflow('.github/workflows/ci.yml'), 'host')
    if (!Array.isArray(steps)) throw new TypeError('host must define steps')
    const names = steps.map((step: unknown) => isRecord(step) ? step.name ?? step.uses : undefined)
    const whitespace = names.indexOf('Check whitespace in the pull request\'s changes')
    expect(steps[whitespace]).toEqual({
      name: 'Check whitespace in the pull request\'s changes',
      if: "github.event_name == 'pull_request'",
      env: {
        BASE_SHA: '${{ github.event.pull_request.base.sha }}',
        HEAD_SHA: '${{ github.event.pull_request.head.sha }}',
      },
      run: 'git diff --check "$BASE_SHA...$HEAD_SHA"',
    })
    // The merge base can be any number of commits behind either tip, and the check needs no installed dependency.
    expect(names[whitespace - 1]).toMatch(/^actions\/checkout@/)
    expect(steps[whitespace - 1]).toMatchObject({ with: { 'fetch-depth': 0 } })
    expect(whitespace).toBeLessThan(names.indexOf('Install (immutable)'))
  })
})

function loadWorkflow(path: string): Record<string, unknown> {
  const workflow: unknown = yaml.load(readFileSync(resolve(root, path), 'utf8'))
  if (!isRecord(workflow)) throw new TypeError(`${path} must define a workflow`)
  return workflow
}

function nodeStepSource(job: Record<string, unknown>, id: string): string {
  if (!Array.isArray(job.steps)) throw new Error('Node workflow job must define steps')
  const step: unknown = job.steps.find(value => isRecord(value) && value.id === id)
  if (!isRecord(step) || typeof step.run !== 'string') throw new Error(`Missing Node workflow step: ${id}`)
  const source = step.run.split("<<'JS'\n")[1]?.split('\nJS')[0]?.replace(/^import .*;\n/gm, '')
  if (source === undefined) throw new Error(`Workflow step ${id} must contain an executable Node script`)
  return source
}

function workflowEvent(workflow: Record<string, unknown>, event: string): Record<string, unknown> {
  if (!isRecord(workflow.on) || !isRecord(workflow.on[event])) {
    throw new TypeError(`workflow must define the ${event} event`)
  }
  return workflow.on[event]
}

function workflowJob(workflow: Record<string, unknown>, job: string): Record<string, unknown> {
  if (!isRecord(workflow.jobs) || !isRecord(workflow.jobs[job])) {
    throw new TypeError(`workflow must define the ${job} job`)
  }
  return workflow.jobs[job]
}

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value)
}
