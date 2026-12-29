/**
 * Prepare a standalone Windows x64 Desktop Host + Primary Runtime target for WinUI 3 packaging
 * without building or referencing Electron (apps/desktop).
 *
 * Outputs:
 *   <output>/runtime/primary-runtime/   (Node, pnpm, Python via scripts/primary-runtime/prepare.ts)
 *   <output>/runtime/versions.json      (node & pnpm versions derived from primary-runtime)
 *   <output>/dsh/node_modules/...       (@deepseek-ai/dsh-desktop-host production deployment)
 *   <output>/dsh/desktop-runtime.json   (win32-x64 standalone manifest validated by build.ps1)
 */

import { spawnSync } from 'node:child_process'
import { cpSync, existsSync, mkdirSync, readFileSync, rmSync, writeFileSync } from 'node:fs'
import { dirname, join, resolve } from 'node:path'
import { fileURLToPath } from 'node:url'
import { parseArgs } from 'node:util'

const __dirname = dirname(fileURLToPath(import.meta.url))
const REPO_ROOT = resolve(__dirname, '..', '..', '..')
const DEFAULT_OUTPUT = resolve(__dirname, '..', '.winui-build', 'targets', 'win-x64')
const DEFAULT_CACHE = resolve(__dirname, '..', '.winui-build', 'downloads')

function readJson(path) {
  return JSON.parse(readFileSync(path, 'utf8'))
}

function runCommand(command, args, cwd, label) {
  const result = spawnSync(command, args, {
    cwd,
    stdio: 'inherit',
    shell: process.platform === 'win32' && (command === 'pnpm' || command === 'npx'),
  })
  if (result.error) {
    throw new Error(`winui-target (${label}): failed to spawn ${command}: ${result.error.message}`)
  }
  if (result.status !== 0) {
    throw new Error(`winui-target (${label}): ${command} exited with code ${String(result.status)}`)
  }
}

export function resolveStandaloneTargetPaths(outputDir = DEFAULT_OUTPUT, cacheDir = DEFAULT_CACHE) {
  const root = resolve(outputDir)
  return {
    root,
    cache: resolve(cacheDir),
    runtime: join(root, 'runtime'),
    primaryRuntime: join(root, 'runtime', 'primary-runtime'),
    versionsFile: join(root, 'runtime', 'versions.json'),
    dsh: join(root, 'dsh'),
    dshManifest: join(root, 'dsh', 'desktop-runtime.json'),
    hostEntry: join(root, 'dsh', 'node_modules', '@deepseek-ai', 'dsh-desktop-host', 'lib', 'index.js'),
    nodeExe: join(root, 'runtime', 'primary-runtime', 'dependencies', 'node', 'bin', 'node.exe'),
    pnpmMjs: join(root, 'runtime', 'primary-runtime', 'dependencies', 'pnpm', 'bin', 'pnpm.mjs'),
  }
}

function verifyRequiredFiles(paths) {
  const required = [
    paths.hostEntry,
    paths.dshManifest,
    paths.nodeExe,
    paths.pnpmMjs,
    paths.versionsFile,
  ]
  const missing = required.filter(file => !existsSync(file))
  if (missing.length > 0) {
    throw new Error(`winui-target: missing required packaged files:\n  ${missing.join('\n  ')}`)
  }
}

async function main() {
  const { values } = parseArgs({
    options: {
      output: { type: 'string', default: DEFAULT_OUTPUT },
      cache: { type: 'string', default: DEFAULT_CACHE },
      'skip-build-artifacts': { type: 'boolean', default: false },
      'dry-run': { type: 'boolean', default: false },
    },
  })

  const paths = resolveStandaloneTargetPaths(values.output, values.cache)
  const rootPkg = readJson(join(REPO_ROOT, 'package.json'))
  const hostPkg = readJson(join(REPO_ROOT, 'apps', 'desktop-host', 'package.json'))

  if (values['dry-run']) {
    console.log(JSON.stringify({
      ok: true,
      mode: 'dry-run',
      repoRoot: REPO_ROOT,
      version: rootPkg.version,
      hostPackage: hostPkg.name,
      paths,
    }, null, 2))
    return
  }

  mkdirSync(paths.root, { recursive: true })
  mkdirSync(paths.cache, { recursive: true })

  // 1. Ensure workspace artifacts for apps/desktop-host and its workspace dependencies are built.
  const workspaceHostEntry = join(REPO_ROOT, 'apps', 'desktop-host', 'lib', 'index.js')
  if (!values['skip-build-artifacts'] || !existsSync(workspaceHostEntry)) {
    runCommand('pnpm', ['run', 'build:artifacts'], REPO_ROOT, 'build:artifacts')
  }

  // 2. Prepare standalone win-x64 primary-runtime (Node, pnpm, Python) directly from scripts/primary-runtime.
  rmSync(paths.runtime, { recursive: true, force: true })
  mkdirSync(paths.runtime, { recursive: true })
  runCommand(
    'pnpm',
    [
      'exec', 'tsx', 'scripts/primary-runtime/prepare.ts',
      '--target', 'win-x64',
      '--output', paths.runtime,
      '--cache', paths.cache,
      '--version', String(rootPkg.version),
    ],
    REPO_ROOT,
    'prepare:primary-runtime',
  )

  const primaryManifestPath = join(paths.primaryRuntime, 'runtime.json')
  if (!existsSync(primaryManifestPath)) {
    throw new Error(`winui-target: primary-runtime manifest not found at ${primaryManifestPath}`)
  }
  const primaryManifest = readJson(primaryManifestPath)
  const nodeVersion = String(primaryManifest?.dependencies?.node?.version ?? primaryManifest?.node ?? process.versions.node)
  const pnpmVersion = String(primaryManifest?.dependencies?.pnpm?.version ?? primaryManifest?.pnpm ?? '')
  if (!pnpmVersion) {
    throw new Error('winui-target: primary-runtime manifest is missing pnpm version')
  }

  writeFileSync(
    paths.versionsFile,
    `${JSON.stringify({ schemaVersion: 1, node: nodeVersion, pnpm: pnpmVersion, source: 'winui-standalone' }, null, 2)}\n`,
    'utf8',
  )

  // 3. Deploy @deepseek-ai/dsh-desktop-host production tree into <target>/dsh without Electron.
  rmSync(paths.dsh, { recursive: true, force: true })
  mkdirSync(paths.dsh, { recursive: true })
  runCommand(
    'pnpm',
    ['--filter', '@deepseek-ai/dsh-desktop-host', 'deploy', '--prod', '--legacy', paths.dsh],
    REPO_ROOT,
    'deploy:desktop-host',
  )

  // Ensure @deepseek-ai/dsh-desktop-host itself is materialized under dsh/node_modules/@deepseek-ai/dsh-desktop-host
  // so host-bridge/launcher.mjs and stage-host.ps1 resolve the identical installed layout.
  const installedHostDir = join(paths.dsh, 'node_modules', '@deepseek-ai', 'dsh-desktop-host')
  if (!existsSync(join(installedHostDir, 'lib', 'index.js'))) {
    mkdirSync(installedHostDir, { recursive: true })
    cpSync(join(REPO_ROOT, 'apps', 'desktop-host', 'package.json'), join(installedHostDir, 'package.json'))
    cpSync(join(REPO_ROOT, 'apps', 'desktop-host', 'lib'), join(installedHostDir, 'lib'), { recursive: true })
  }

  writeFileSync(
    paths.dshManifest,
    `${JSON.stringify({
      schemaVersion: 1,
      platform: 'win32',
      arch: 'x64',
      version: String(rootPkg.version),
      hostPackage: String(hostPkg.name),
      node: nodeVersion,
      pnpm: pnpmVersion,
      source: 'winui-standalone',
    }, null, 2)}\n`,
    'utf8',
  )

  verifyRequiredFiles(paths)
  console.log(`winui-target: prepared standalone win32-x64 host target at ${paths.root}`)
}

if (process.argv[1] && resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  await main()
}
