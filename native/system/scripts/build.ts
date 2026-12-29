/**
 * Build this host's declared system binaries. Landlock is a static musl
 * executable; flock uses stable Node-API with separate Linux libc builds.
 * POSIX Node headers come from DSH_NODE_INCLUDE, the running Node installation, or node-api-headers; Windows UIA
 * delegates to the pinned Rust MSVC build.
 */
import { spawnSync } from 'node:child_process'
import { existsSync, lstatSync, mkdirSync, mkdtempSync, readdirSync, readFileSync, renameSync, rmSync, statSync } from 'node:fs'
import { createRequire } from 'node:module'
import { basename, dirname, join, resolve } from 'node:path'
import { parseArgs } from 'node:util'

const root = resolve(import.meta.dirname, '..')
const { values } = parseArgs({
  options: {
    'host-addon-only': { type: 'boolean' },
    'allow-missing-node-headers': { type: 'boolean' },
  },
  allowPositionals: false,
})
const requiredNative = process.env.DSH_REQUIRE_NATIVE_FLOCK
if (requiredNative !== undefined && requiredNative !== '' && requiredNative !== '0' && requiredNative !== '1') {
  throw new Error(`build: DSH_REQUIRE_NATIVE_FLOCK must be 0 or 1, got ${JSON.stringify(requiredNative)}`)
}
const allowMissingHeaders = values['host-addon-only'] === true
  && values['allow-missing-node-headers'] === true
  && requiredNative !== '1'
  && process.env.CI !== 'true'
if (values['allow-missing-node-headers'] === true && values['host-addon-only'] !== true) {
  throw new Error('build: --allow-missing-node-headers requires --host-addon-only')
}
const hostAddonOnly = values['host-addon-only'] === true
const sources: Record<string, string> = {
  'landlock-run': 'packages/entry/src/main.c',
  flock: 'packages/entry/src/flock.c',
}

interface Binary {
  tool: string
  kind: string
  path: string
  napi?: number
  libc?: string
}

if (process.platform === 'win32') {
  const result = spawnSync(process.execPath, [join(root, 'scripts/build-windows-uia.mjs'), '--arch', process.arch], {
    stdio: 'inherit',
  })
  if (result.error) throw result.error
  if (result.status !== 0) throw new Error(`build: Windows UIA failed (${result.status ?? result.signal})`)
  process.exit(0)
}
if (process.platform !== 'linux' && process.platform !== 'darwin') {
  if (hostAddonOnly) process.exit(0)
  throw new Error('build: system binaries are built on Linux, macOS, or Windows; no native target for this host')
}
const host = `${process.platform}-${process.arch}`
const libc = process.platform === 'linux'
  ? ((process.report.getReport() as { header: { glibcVersionRuntime?: string } }).header.glibcVersionRuntime ? 'glibc' : 'musl')
  : undefined
const headers = resolve(dirname(process.execPath), '../include/node')

/** Locate Node-API headers: an explicit override, the running Node, then the installed node-api-headers package. */
function resolveHeaders(): string | undefined {
  const override = process.env.DSH_NODE_INCLUDE
  if (override !== undefined && override !== '') {
    const path = resolve(override)
    if (!existsSync(join(path, 'node_api.h'))) {
      throw new Error(`build: DSH_NODE_INCLUDE does not contain node_api.h: ${path}`)
    }
    return path
  }
  if (existsSync(join(headers, 'node_api.h'))) return headers
  const require = createRequire(join(root, 'package.json'))
  for (const search of require.resolve.paths('node-api-headers') ?? []) {
    const path = join(search, 'node-api-headers', 'include')
    if (existsSync(join(path, 'node_api.h'))) return path
  }
  return undefined
}

/** Check that an existing addon matches this host and is no older than its source. */
function usableExistingAddon(output: string, source: string): boolean {
  if (!existsSync(output)) return false
  const stat = lstatSync(output)
  if (!stat.isFile() || stat.mtimeMs < statSync(source).mtimeMs) return false
  const data = readFileSync(output)
  if (!data.includes(Buffer.from('napi_register_module_v1'))
    || !data.includes(Buffer.from('node_api_module_get_api_version_v1'))) return false
  if (process.platform === 'linux') {
    const machine = process.arch === 'x64' ? 62 : process.arch === 'arm64' ? 183 : -1
    if (data.length < 64 || data.readUInt32LE(0) !== 0x464c457f || data[4] !== 2 || data[5] !== 1
      || data.readUInt16LE(16) !== 3 || data.readUInt16LE(18) !== machine) return false
  } else {
    const machine = process.arch === 'x64' ? 0x01000007 : process.arch === 'arm64' ? 0x0100000c : -1
    if (data.length < 32 || data.readUInt32LE(0) !== 0xfeedfacf || data.readUInt32LE(4) !== machine
      || data.readUInt32LE(12) !== 8) return false
  }
  const loaded = spawnSync(process.execPath, ['-e',
    'const addon = require(process.argv[1]); if (typeof addon.tryLock !== "function") process.exit(1)', output],
  { encoding: 'utf8', timeout: 10_000 })
  return loaded.status === 0
}

let built = 0
let deferred = 0
let resolvedHeaders: ReturnType<typeof resolveHeaders> | undefined

for (const name of readdirSync(join(root, 'packages')).sort()) {
  const dir = join(root, 'packages', name)
  const metadata = join(dir, 'prebuilds.json')
  if (!existsSync(metadata)) continue
  const spec = JSON.parse(readFileSync(metadata, 'utf8')) as { platform: string; binaries: Binary[] }
  if (spec.platform !== host) continue

  for (const binary of spec.binaries) {
    if (hostAddonOnly && (binary.kind !== 'node-api' || (binary.libc !== undefined && binary.libc !== libc))) continue
    const source = sources[binary.tool]
    if (source === undefined) throw new Error(`build: unknown tool ${binary.tool}`)
    const output = join(dir, binary.path)
    mkdirSync(dirname(output), { recursive: true })
    let compiler: string
    let flags: string[]

    if (binary.kind === 'static-musl' && process.platform === 'linux' && binary.tool === 'landlock-run') {
      compiler = 'musl-gcc'
      flags = ['-std=c11', '-Os', '-Wall', '-Wextra', '-Werror', '-static', '-s']
    } else if (binary.kind === 'node-api' && binary.tool === 'flock' && binary.napi === 8) {
      resolvedHeaders ??= resolveHeaders()
      if (resolvedHeaders === undefined) {
        const diagnostic = `Node-API headers missing at ${headers}; use a Node installation with development headers, set DSH_NODE_INCLUDE, or install node-api-headers`
        if (!allowMissingHeaders) throw new Error(`build: ${diagnostic}`)
        if (usableExistingAddon(output, join(root, source))) {
          console.error(`build: warning: ${diagnostic}. Reusing existing ${basename(dir)}/${binary.path} for local tests.`)
        } else {
          if (existsSync(output)) {
            rmSync(output, { force: true })
            console.error(`build: removed stale or invalid ${basename(dir)}/${binary.path}`)
          }
          console.error(`build: warning: ${diagnostic}. Skipping flock addon for local tests; unrelated tests can run, but flock acquisition will fail. Set DSH_REQUIRE_NATIVE_FLOCK=1 to require the addon.`)
        }
        deferred++
        continue
      }
      if (resolvedHeaders !== headers) {
        console.error(`build: using Node-API headers from ${resolvedHeaders}`)
      }
      compiler = process.platform === 'linux' && binary.libc === 'musl' ? 'musl-gcc' : 'cc'
      flags = ['-std=c11', '-O2', '-Wall', '-Wextra', '-Werror', '-fPIC', '-fvisibility=hidden', '-DNAPI_VERSION=8', '-I', resolvedHeaders]
      if (process.platform === 'darwin') {
        if (binary.libc !== undefined) throw new Error('build: macOS flock does not select a Linux libc')
        flags.push('-bundle', '-undefined', 'dynamic_lookup', '-mmacosx-version-min=11.0')
      } else {
        if (binary.libc !== 'glibc' && binary.libc !== 'musl') {
          throw new Error('build: Linux flock must select glibc or musl')
        }
        flags.push('-shared')
      }
    } else {
      throw new Error(`build: unsupported ${binary.tool}/${binary.kind} target on ${host}`)
    }

    mkdirSync(join(root, '.release'), { recursive: true })
    const temporary = mkdtempSync(join(root, '.release', 'native-build-'))
    try {
      const pending = join(temporary, basename(output))
      const result = spawnSync(compiler, [...flags, '-o', pending, join(root, source)], { stdio: 'inherit' })
      if (result.error) throw result.error
      if (result.status !== 0) throw new Error(`build: ${compiler} failed for ${binary.path}`)
      // Readers never see a truncated addon when source checks build concurrently.
      renameSync(pending, output)
    } finally {
      rmSync(temporary, { recursive: true, force: true })
    }
    console.log(`build: built ${basename(dir)}/${binary.path}`)
    built++
  }
}
if (built === 0 && deferred === 0) throw new Error(`build: no declared binaries for ${host}`)
