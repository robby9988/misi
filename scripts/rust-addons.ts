/** Rust accelerators distributed in the Windows x64 Desktop runtime and npm packages. */
import { createHash } from 'node:crypto'
import { globSync, readFileSync } from 'node:fs'
import { basename, join, resolve } from 'node:path'
import { isDeepStrictEqual } from 'node:util'
import { matchingArchitecture } from '../apps/desktop-winui/packaging/scripts/native-package-builds.mjs'

/** Each accelerator has one Cargo cdylib and a fixed set of required Node-API functions. */
export const rustAddons = [
  { directory: 'packages/fs/fs-patch', library: 'dsh_fs_patch_native', functions: ['applyHunks', 'diffHunks'] },
  { directory: 'packages/terminal/terminal-bash', library: 'dsh_terminal_native', functions: ['canEvictPrefix'] },
  { directory: 'packages/session/session-persistence-jsonl', library: 'dsh_session_zstd', functions: ['decodeFrames'] },
] as const

/** One source package and its loadable library. */
export type RustAddon = typeof rustAddons[number]

const root = resolve(import.meta.dirname, '..')

/**
 * Resolve an npm package's optional accelerator.
 * @param name - Full workspace package name.
 * @returns The declared crate when the package ships a Rust accelerator.
 */
export function rustAddonFor(name: string | undefined): RustAddon | undefined {
  return rustAddons.find(addon => name === `@deepseek-ai/dsh-${basename(addon.directory)}`)
}

/**
 * Read the same pinned compiler as the Windows process addon and the Windows release job.
 * @returns Rustup toolchain channel.
 */
export function windowsRustToolchain(): string {
  const pin = readFileSync(join(root, 'packages/subprocess/win32-process/native/rust-toolchain.toml'), 'utf8')
  const channel = /^channel\s*=\s*"([\d.]+)"/mu.exec(pin)?.[1]
  if (!channel) throw new Error('Windows native toolchain pin is missing')
  return channel
}

/**
 * Files materialized next to the package's existing caller-relative loader.
 * @param addon - Library to distribute.
 * @returns Package-relative binary and build record paths.
 */
export function rustAddonFiles(addon: RustAddon): [string, string] {
  return [`native/${addon.library}.node`, `native/${addon.library}.json`]
}

/** Git may check the same Rust sources out with CRLF on the builder and LF on the pack host. */
function sourceDigest(addon: RustAddon): string {
  const cwd = join(root, addon.directory, 'native')
  const hash = createHash('sha256')
  const paths = ['Cargo.toml', 'Cargo.lock', 'build.rs', ...globSync('src/**/*.rs', { cwd })]
  for (const path of paths.map(file => file.replaceAll('\\', '/')).sort()) {
    hash.update(path).update('\0').update(readFileSync(join(cwd, path), 'utf8').replaceAll('\r\n', '\n')).update('\0')
  }
  return hash.digest('hex')
}

/**
 * Bind the Windows binary to its package version, locked sources and build toolchain.
 * @param addon - Source crate selected by the build or release family.
 * @param version - Version of the containing npm package.
 * @param bytes - File bytes before Desktop code signing.
 * @returns Expected build record for a Windows x64 DLL.
 */
export function windowsRustRecord(addon: RustAddon, version: string, bytes: Buffer) {
  if (!matchingArchitecture(bytes, { platform: 'win32', arch: 'x64' })) {
    throw new Error(`${addon.library} is not a Windows x64 PE image`)
  }
  const pe = bytes.readUInt32LE(0x3c)
  if (pe + 26 > bytes.length || bytes.readUInt16LE(pe + 24) !== 0x20b || !(bytes.readUInt16LE(pe + 22) & 0x2000)) {
    throw new Error(`${addon.library} is not a PE32+ DLL`)
  }
  return {
    platform: 'win32-x64',
    file: `${addon.library}.node`,
    version,
    toolchain: windowsRustToolchain(),
    sourceSha256: sourceDigest(addon),
    bytes: bytes.length,
    sha256: createHash('sha256').update(bytes).digest('hex'),
  }
}

/**
 * Check a Windows artifact without executing it on the host that packs the release.
 * @param addon - Expected accelerator.
 * @param version - Version of the containing npm package.
 * @param bytes - Binary read from the package or archive.
 * @param record - UTF-8 build record accompanying the binary.
 */
export function verifyWindowsRustAddon(addon: RustAddon, version: string, bytes: Buffer, record: string): void {
  if (!isDeepStrictEqual(JSON.parse(record), windowsRustRecord(addon, version, bytes))) {
    throw new Error(`${addon.library} does not match its Windows build record or package sources`)
  }
}
