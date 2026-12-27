/** Build the optional Rust accelerators with Cargo, then load them under the target Node runtime. */
import { execFileSync } from 'node:child_process'
import { randomUUID } from 'node:crypto'
import { existsSync, readFileSync, renameSync, rmSync, writeFileSync } from 'node:fs'
import { createRequire } from 'node:module'
import { basename, join, resolve } from 'node:path'
import { parseArgs } from 'node:util'
import {
  rustAddonFiles, rustAddons, verifyWindowsRustAddon, windowsRustRecord, windowsRustToolchain, type RustAddon,
} from './rust-addons.ts'

const root = resolve(import.meta.dirname, '..')
const windowsX64 = process.platform === 'win32' && process.arch === 'x64'

interface CargoMessage {
  reason: string
  target?: { name: string; crate_types: string[] }
  filenames?: string[]
}

function compile(addon: RustAddon, directory: string): Buffer {
  const target = process.env.CARGO_TARGET_DIR
  const targetDir = target ? resolve(directory, target) : join(root, '.dsh-build/rust-addons')
  const output = execFileSync('cargo', [
    ...windowsX64 ? [`+${windowsRustToolchain()}`] : [],
    'rustc', '--release', '--locked', '--manifest-path', 'Cargo.toml', '--message-format=json-render-diagnostics',
    // The standalone Windows installer must also work without a separate VC runtime.
    ...windowsX64 ? ['--', '-C', 'target-feature=+crt-static'] : [],
  ], {
    cwd: join(directory, 'native'),
    env: { ...process.env, CARGO_TARGET_DIR: targetDir },
    stdio: ['ignore', 'pipe', 'inherit'], encoding: 'utf8', windowsHide: true,
  })
  for (const line of output.trim().split('\n')) {
    const message = JSON.parse(line) as CargoMessage
    if (message.reason !== 'compiler-artifact' || message.target?.name !== addon.library
      || !message.target.crate_types.includes('cdylib')) continue
    const file = message.filenames?.find(path => /\.(?:dll|dylib|so)$/u.test(path))
    if (file) return readFileSync(file)
  }
  throw new Error(`Cargo did not emit a shared library for ${addon.library}`)
}

/** A running Windows Host can hold a loaded DLL open across an incremental build. */
function install(path: string, contents: Buffer): void {
  if (existsSync(path) && readFileSync(path).equals(contents)) return
  const staged = `${path}.${randomUUID()}.tmp`
  try {
    writeFileSync(staged, contents, { flag: 'wx' })
    renameSync(staged, path)
  } finally {
    rmSync(staged, { force: true })
  }
}

function prepare(addon: RustAddon, check: boolean): void {
  const directory = join(root, addon.directory)
  const { version } = JSON.parse(readFileSync(join(directory, 'package.json'), 'utf8')) as { version: string }
  const [binary, inventory] = rustAddonFiles(addon)
  const path = join(directory, binary)
  const record = join(directory, inventory)
  if (!check) {
    const bytes = compile(addon, directory)
    const metadata = windowsX64 ? windowsRustRecord(addon, version, bytes) : undefined
    install(path, bytes)
    if (metadata) install(record, Buffer.from(`${JSON.stringify(metadata, null, 2)}\n`))
  }
  if (windowsX64) verifyWindowsRustAddon(addon, version, readFileSync(path), readFileSync(record, 'utf8'))
  const loaded = createRequire(import.meta.url)(path) as Record<string, unknown>
  for (const name of addon.functions) {
    if (typeof loaded[name] !== 'function') throw new Error(`${binary} lacks the required ${name} export`)
  }
  console.log(`Verified ${addon.library} for ${process.platform}-${process.arch} (${version})`)
}

const { values } = parseArgs({ options: {
  package: { type: 'string' },
  check: { type: 'boolean' },
  windows: { type: 'boolean' },
} })
const selected = rustAddons.filter(addon => values.package === undefined || basename(addon.directory) === values.package)
if (selected.length === 0) throw new Error(`Unknown Rust accelerator package: ${values.package}`)
if (!values.windows || windowsX64) {
  for (const addon of selected) prepare(addon, values.check === true)
}
