/**
 * Prepare a standalone Windows x64 Desktop Host + Primary Runtime target for WinUI 3 packaging
 * without building or referencing Electron (apps/desktop).
 *
 * Outputs:
 *   <output>/runtime/primary-runtime/   (Node, pnpm, Python via scripts/primary-runtime/prepare.ts)
 *   <output>/runtime/versions.json      (node & pnpm versions derived from primary-runtime)
 *   <output>/dsh/node_modules/...       (@deepseek-ai/dsh-desktop-host hoisted, dereferenced prod tree)
 *   <output>/dsh/desktop-runtime.json   (win32-x64 standalone manifest validated by build.ps1)
 */

import { spawnSync } from 'node:child_process'
import {
  copyFileSync,
  cpSync,
  existsSync,
  lstatSync,
  mkdirSync,
  readdirSync,
  readFileSync,
  realpathSync,
  renameSync,
  rmSync,
  statSync,
  writeFileSync,
} from 'node:fs'
import { delimiter, dirname, extname, join, resolve } from 'node:path'
import { fileURLToPath } from 'node:url'
import { parseArgs } from 'node:util'

const __dirname = dirname(fileURLToPath(import.meta.url))
const REPO_ROOT = resolve(__dirname, '..', '..', '..')
const DEFAULT_OUTPUT = resolve(__dirname, '..', '.winui-build', 'targets', 'win-x64')
const DEFAULT_CACHE = resolve(__dirname, '..', '.winui-build', 'downloads')

/**
 * Workspace packages whose top-level dsh/node_modules/<name>/package.json and lib/*.js
 * are patched and version-verified by stage-host.ps1.
 */
export const STAGE_HOST_WORKSPACE_PROJECTS = [
  'apps/desktop-host',
  'apps/cli',
  'packages/boot/app-boot',
  'packages/bundle/desktop-app',
  'packages/memory/command-memory',
  'packages/memory/memory-local',
  'packages/api/workspace-controller',
  'packages/boot/plugin-registry-probe',
  'packages/session/session-tool-results',
  'packages/session/session-status',
  'packages/host/directory-picker',
  'packages/host/directory-picker-browse',
  'packages/experimental/forge-panel',
  'packages/experimental/forge-bundle',
  'packages/experimental/office-preview',
  'packages/experimental/frame-forwarding',
  'packages/experimental/office-frame-forwarding-bundle',
]

function readJson(path) {
  return JSON.parse(readFileSync(path, 'utf8'))
}

/**
 * Resolve a shell-free pnpm invocation so Windows paths containing spaces or cmd.exe
 * metacharacters (&, |, (), %) are never parsed through cmd.exe (shell: true).
 */
export function resolvePnpmInvocation(
  env = process.env,
  platform = process.platform,
  execPath = process.execPath,
) {
  if (platform !== 'win32') {
    return { command: 'pnpm', argsPrefix: [] }
  }

  const npmExecPath = env.npm_execpath
  if (npmExecPath && /.(?:c|m)?js$/iu.test(npmExecPath) && existsSync(npmExecPath)) {
    return { command: execPath, argsPrefix: [npmExecPath] }
  }

  const corepackJs = join(dirname(execPath), 'node_modules', 'corepack', 'dist', 'corepack.js')
  if (existsSync(corepackJs)) {
    return { command: execPath, argsPrefix: [corepackJs, 'pnpm'] }
  }

  const pathEntries = (env.PATH ?? env.Path ?? '').split(delimiter).filter(Boolean)
  for (const dir of pathEntries) {
    const exeCandidate = join(dir, 'pnpm.exe')
    if (existsSync(exeCandidate)) {
      return { command: exeCandidate, argsPrefix: [] }
    }
    for (const jsName of ['pnpm.cjs', 'pnpm.mjs', 'pnpm.js']) {
      const jsCandidate = join(dir, jsName)
      if (existsSync(jsCandidate)) {
        return { command: execPath, argsPrefix: [jsCandidate] }
      }
    }
    const cmdCandidate = join(dir, 'pnpm.cmd')
    if (existsSync(cmdCandidate)) {
      const shim = readFileSync(cmdCandidate, 'utf8')
      const match = shim.match(/%(?:~dp0|dp0%)[\\/]([^"\r\n]+\.(?:c|m)?js)/iu)
      if (match) {
        const scriptPath = resolve(dir, match[1].replace(/\\/g, '/'))
        if (existsSync(scriptPath)) {
          return { command: execPath, argsPrefix: [scriptPath] }
        }
      }
    }
  }

  throw new Error(
    'winui-target: could not resolve a shell-free pnpm executable on Windows ' +
    '(checked npm_execpath, corepack.js, and PATH for pnpm.exe / pnpm.cjs / pnpm.cmd shim).',
  )
}

function runCommand(command, args, cwd, label) {
  const result = spawnSync(command, args, {
    cwd,
    stdio: 'inherit',
    shell: false,
  })
  if (result.error) {
    throw new Error(`winui-target (${label}): failed to spawn ${command}: ${result.error.message}`)
  }
  if (result.status !== 0) {
    throw new Error(`winui-target (${label}): ${command} exited with code ${String(result.status)}`)
  }
}

function runPnpm(args, cwd, label) {
  const { command, argsPrefix } = resolvePnpmInvocation()
  runCommand(command, [...argsPrefix, ...args], cwd, label)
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

/**
 * Recursively copy a directory tree while dereferencing every symlink into real files/directories
 * (skipping broken symlinks in .bin shims) so build.ps1's ReparsePoint check never trips.
 */
export function copyTreeDereferenced(
  sourceDir,
  targetDir,
  options = {},
) {
  const {
    visitedRealDirs = new Set(),
    skipNestedNodeModules = false,
  } = options
  const realSource = realpathSync(sourceDir)
  if (visitedRealDirs.has(realSource)) {
    return
  }
  visitedRealDirs.add(realSource)
  try {
    mkdirSync(targetDir, { recursive: true })
    for (const entry of readdirSync(sourceDir)) {
      if (skipNestedNodeModules && entry === 'node_modules') {
        continue
      }
      const srcPath = join(sourceDir, entry)
      const dstPath = join(targetDir, entry)
      const lstat = lstatSync(srcPath)
      if (lstat.isSymbolicLink()) {
        let targetStat
        try {
          targetStat = statSync(srcPath)
        } catch {
          // Skip dangling symlinks (e.g. optional platform bin shims).
          continue
        }
        if (targetStat.isDirectory()) {
          const realTarget = realpathSync(srcPath)
          if (visitedRealDirs.has(realTarget)) {
            continue
          }
          // When dereferencing a symlinked workspace package directory, omit its
          // repo-local node_modules (runtime deps are already hoisted at top-level).
          copyTreeDereferenced(srcPath, dstPath, {
            visitedRealDirs,
            skipNestedNodeModules: true,
          })
        } else if (targetStat.isFile()) {
          copyFileSync(realpathSync(srcPath), dstPath)
        }
      } else if (lstat.isDirectory()) {
        copyTreeDereferenced(srcPath, dstPath, {
          visitedRealDirs,
          skipNestedNodeModules,
        })
      } else if (lstat.isFile()) {
        copyFileSync(srcPath, dstPath)
      }
    }
  } finally {
    visitedRealDirs.delete(realSource)
  }
}

/**
 * Walk a directory tree with lstatSync and fail immediately if any symlink/reparse point exists.
 */
export function assertNoSymlinks(rootDir) {
  const stack = [rootDir]
  while (stack.length > 0) {
    const current = stack.pop()
    for (const entry of readdirSync(current)) {
      const fullPath = join(current, entry)
      const stat = lstatSync(fullPath)
      if (stat.isSymbolicLink()) {
        throw new Error(`winui-target: symlink found in packaged output (rejected by build.ps1): ${fullPath}`)
      }
      if (stat.isDirectory()) {
        stack.push(fullPath)
      }
    }
  }
}

/**
 * Verify all workspace packages required by stage-host.ps1 exist at top-level
 * dsh/node_modules/<pkg.name>/ with matching versions and built lib/*.js files.
 */
export function verifyStageHostLayout(dshDir, repoRoot = REPO_ROOT) {
  for (const project of STAGE_HOST_WORKSPACE_PROJECTS) {
    const sourceDir = join(repoRoot, project)
    const sourcePkg = readJson(join(sourceDir, 'package.json'))
    const installedDir = join(dshDir, 'node_modules', ...sourcePkg.name.split('/'))
    const installedPkgPath = join(installedDir, 'package.json')
    if (!existsSync(installedPkgPath)) {
      throw new Error(
        `winui-target: missing hoisted workspace package ${sourcePkg.name} (${project}) at ${installedPkgPath}`,
      )
    }
    const installedPkg = readJson(installedPkgPath)
    if (installedPkg.version !== sourcePkg.version) {
      throw new Error(
        `winui-target: version mismatch for ${sourcePkg.name}: expected ${sourcePkg.version}, found ${installedPkg.version}`,
      )
    }
    const libDir = join(installedDir, 'lib')
    if (!existsSync(libDir) || !readdirSync(libDir).some(name => extname(name) === '.js')) {
      throw new Error(`winui-target: missing built lib/*.js for ${sourcePkg.name} at ${libDir}`)
    }
    if (project === 'packages/boot/app-boot') {
      const bootstrap = join(libDir, 'worker', 'profile-resolution-bootstrap.js')
      if (!existsSync(bootstrap)) {
        throw new Error(`winui-target: missing app-boot worker bootstrap at ${bootstrap}`)
      }
    }
  }
}

function verifyRequiredFiles(paths, { skipPrimaryRuntime = false } = {}) {
  const required = [
    paths.hostEntry,
    paths.dshManifest,
  ]
  if (!skipPrimaryRuntime) {
    required.push(paths.nodeExe, paths.pnpmMjs, paths.versionsFile)
  }
  const missing = required.filter(file => !existsSync(file))
  if (missing.length > 0) {
    throw new Error(`winui-target: missing required packaged files:\n  ${missing.join('\n  ')}`)
  }
}

function replaceDirectoryAtomically(stagedDir, destinationDir) {
  const backupDir = `${destinationDir}.prev-${process.pid}-${Date.now()}`
  const hadExisting = existsSync(destinationDir)
  if (hadExisting) {
    renameSync(destinationDir, backupDir)
  }
  try {
    renameSync(stagedDir, destinationDir)
  } catch (error) {
    if (hadExisting && existsSync(backupDir) && !existsSync(destinationDir)) {
      renameSync(backupDir, destinationDir)
    }
    throw error
  }
  if (hadExisting) {
    rmSync(backupDir, { recursive: true, force: true })
  }
}

async function main() {
  const { values } = parseArgs({
    options: {
      output: { type: 'string', default: DEFAULT_OUTPUT },
      cache: { type: 'string', default: DEFAULT_CACHE },
      'skip-build-artifacts': { type: 'boolean', default: false },
      'skip-primary-runtime': { type: 'boolean', default: false },
      'dry-run': { type: 'boolean', default: false },
    },
  })

  const paths = resolveStandaloneTargetPaths(values.output, values.cache)
  const rootPkg = readJson(join(REPO_ROOT, 'package.json'))
  const hostPkg = readJson(join(REPO_ROOT, 'apps', 'desktop-host', 'package.json'))
  const skipPrimaryRuntime = values['skip-primary-runtime']

  if (values['dry-run']) {
    console.log(JSON.stringify({
      ok: true,
      mode: 'dry-run',
      repoRoot: REPO_ROOT,
      version: rootPkg.version,
      hostPackage: hostPkg.name,
      skipPrimaryRuntime,
      stageHostPackages: STAGE_HOST_WORKSPACE_PROJECTS.length,
      paths,
    }, null, 2))
    return
  }

  mkdirSync(paths.root, { recursive: true })
  mkdirSync(paths.cache, { recursive: true })

  // 1. Ensure workspace artifacts for apps/desktop-host and its workspace dependencies are built.
  const workspaceHostEntry = join(REPO_ROOT, 'apps', 'desktop-host', 'lib', 'index.js')
  if (!values['skip-build-artifacts'] || !existsSync(workspaceHostEntry)) {
    runPnpm(['run', 'build:artifacts'], REPO_ROOT, 'build:artifacts')
  }

  // Stage everything in an isolated sibling directory; only swap into <output> after full verification.
  const stagingRoot = `${paths.root}.staging-${process.pid}-${Date.now()}`
  const stagedPaths = resolveStandaloneTargetPaths(stagingRoot, paths.cache)
  const rawDeployDir = join(stagingRoot, '_raw-deploy')
  mkdirSync(stagingRoot, { recursive: true })

  try {
    let nodeVersion = process.versions.node
    let pnpmVersion = String(rootPkg.packageManager ?? '').replace(/^pnpm@/u, '')

    // 2. Prepare standalone win-x64 primary-runtime (Node, pnpm, Python) via scripts/primary-runtime.
    if (!skipPrimaryRuntime) {
      mkdirSync(stagedPaths.runtime, { recursive: true })
      runPnpm(
        [
          'exec', 'tsx', 'scripts/primary-runtime/prepare.ts',
          '--target', 'win-x64',
          '--output', stagedPaths.runtime,
          '--cache', stagedPaths.cache,
        ],
        REPO_ROOT,
        'prepare:primary-runtime',
      )

      const primaryManifestPath = join(stagedPaths.primaryRuntime, 'runtime.json')
      if (!existsSync(primaryManifestPath)) {
        throw new Error(`winui-target: primary-runtime manifest not found at ${primaryManifestPath}`)
      }
      const primaryManifest = readJson(primaryManifestPath)
      nodeVersion = String(primaryManifest?.dependencies?.node?.version ?? primaryManifest?.node ?? process.versions.node)
      pnpmVersion = String(primaryManifest?.dependencies?.pnpm?.version ?? primaryManifest?.pnpm ?? '')
      if (!pnpmVersion) {
        throw new Error('winui-target: primary-runtime manifest is missing pnpm version')
      }

      writeFileSync(
        stagedPaths.versionsFile,
        `${JSON.stringify({ schemaVersion: 1, node: nodeVersion, pnpm: pnpmVersion, source: 'winui-standalone' }, null, 2)}\n`,
        'utf8',
      )
      assertNoSymlinks(stagedPaths.runtime)
    }

    // 3. Deploy @deepseek-ai/dsh-desktop-host production tree into a temp directory with hoisted
    //    node_modules and copy import method, then dereference-copy into staged <target>/dsh.
    mkdirSync(rawDeployDir, { recursive: true })
    runPnpm(
      [
        '--filter', '@deepseek-ai/dsh-desktop-host',
        'deploy', '--prod', '--legacy',
        '--config.node-linker=hoisted',
        '--config.package-import-method=copy',
        '--config.allow-unused-patches=true',
        '--config.strict-dep-builds=false',
        rawDeployDir,
      ],
      REPO_ROOT,
      'deploy:desktop-host',
    )

    mkdirSync(stagedPaths.dsh, { recursive: true })
    const rawNodeModules = join(rawDeployDir, 'node_modules')
    if (!existsSync(rawNodeModules)) {
      throw new Error(`winui-target: pnpm deploy did not produce node_modules at ${rawNodeModules}`)
    }
    copyTreeDereferenced(rawNodeModules, join(stagedPaths.dsh, 'node_modules'))

    // Remove pnpm virtual store remnants if any exist under node_modules/.pnpm so no nested
    // duplicate/link structures remain in the hoisted layout.
    rmSync(join(stagedPaths.dsh, 'node_modules', '.pnpm'), { recursive: true, force: true })

    // Materialize @deepseek-ai/dsh-desktop-host itself under dsh/node_modules/@deepseek-ai/dsh-desktop-host
    // so host-bridge/launcher.mjs and stage-host.ps1 resolve the identical installed layout.
    const installedHostDir = join(stagedPaths.dsh, 'node_modules', '@deepseek-ai', 'dsh-desktop-host')
    rmSync(installedHostDir, { recursive: true, force: true })
    mkdirSync(installedHostDir, { recursive: true })
    cpSync(join(REPO_ROOT, 'apps', 'desktop-host', 'package.json'), join(installedHostDir, 'package.json'))
    copyTreeDereferenced(join(REPO_ROOT, 'apps', 'desktop-host', 'lib'), join(installedHostDir, 'lib'))

    // Ensure every stage-host.ps1 workspace package is present at top-level dsh/node_modules/<name>.
    for (const project of STAGE_HOST_WORKSPACE_PROJECTS) {
      if (project === 'apps/desktop-host') continue
      const sourceDir = join(REPO_ROOT, project)
      const sourcePkg = readJson(join(sourceDir, 'package.json'))
      const installedDir = join(stagedPaths.dsh, 'node_modules', ...sourcePkg.name.split('/'))
      if (!existsSync(join(installedDir, 'package.json')) || !existsSync(join(installedDir, 'lib'))) {
        rmSync(installedDir, { recursive: true, force: true })
        mkdirSync(installedDir, { recursive: true })
        cpSync(join(sourceDir, 'package.json'), join(installedDir, 'package.json'))
        copyTreeDereferenced(join(sourceDir, 'lib'), join(installedDir, 'lib'))
      }
    }

    writeFileSync(
      join(stagedPaths.dsh, 'package.json'),
      `${JSON.stringify({
        name: '@deepseek-ai/dsh-desktop-runtime',
        private: true,
        version: String(rootPkg.version),
        type: 'module',
      }, null, 2)}\n`,
      'utf8',
    )

    writeFileSync(
      stagedPaths.dshManifest,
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

    // 4. Strictly validate staged output before touching the destination target directory.
    assertNoSymlinks(stagedPaths.dsh)
    verifyStageHostLayout(stagedPaths.dsh, REPO_ROOT)
    verifyRequiredFiles(stagedPaths, { skipPrimaryRuntime })

    // 5. Commit staged directories into <output>.
    if (!skipPrimaryRuntime) {
      replaceDirectoryAtomically(stagedPaths.runtime, paths.runtime)
    }
    replaceDirectoryAtomically(stagedPaths.dsh, paths.dsh)

    console.log(`winui-target: prepared standalone win32-x64 host target at ${paths.root}`)
  } finally {
    rmSync(stagingRoot, { recursive: true, force: true })
  }
}

if (process.argv[1] && resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  await main()
}
