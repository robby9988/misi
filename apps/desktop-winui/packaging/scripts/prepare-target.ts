import { execFileSync } from 'node:child_process'
import { mkdirSync, rmSync } from 'node:fs'
import { join, resolve } from 'node:path'
import { releaseFamily } from '../../../../scripts/release/families.ts'
import { packFamilyMembers } from '../../../../scripts/release/pack.ts'
import { prepareDesktopPackageSet } from './prepare-package-set.ts'
import { preparePrimaryRuntime } from './prepare-primary-runtime.ts'
import { paths } from './paths.ts'
import { scrubWindowsSigningEnvironment } from './windows-sign.mjs'

if (process.platform !== 'win32' || process.arch !== 'x64') throw new Error('WinUI requires Windows x64')
const cwd = resolve(import.meta.dirname, '../../../..')
const pnpm = resolve(import.meta.dirname, '../../node_modules/pnpm/bin/pnpm.cjs')
const env = scrubWindowsSigningEnvironment(process.env)
function run(...args: string[]): void {
  execFileSync(process.execPath, [pnpm, ...args], { cwd, env, stdio: 'inherit' })
}

const packed = join(paths.root, 'packed')
const dsh = join(packed, 'dsh')
const vendor = join(packed, 'vendor')
const native = join(packed, 'native')
rmSync(paths.target, { recursive: true, force: true })
rmSync(packed, { recursive: true, force: true })
mkdirSync(native, { recursive: true })
await preparePrimaryRuntime()
await packFamilyMembers(cwd, releaseFamily('dsh'), dsh, 4, 'runtime-staging')
run('--dir', 'apps/desktop-host', 'pack', '--pack-destination', dsh)
run('run', 'release:pack', '--family', 'vendor', '--out', vendor)
run('--dir', 'native/system', 'run', 'build:ts')
run('--dir', 'native/system', 'run', 'build:native')
run('exec', 'node', 'native/system/scripts/pack-release.mjs', native, '--current-platform-only')
prepareDesktopPackageSet([dsh, vendor, native], paths.packageSet, { platform: 'win32', arch: 'x64' })
execFileSync(process.execPath, ['--import', 'tsx/esm', join(import.meta.dirname, 'prepare-dsh.ts')], {
  cwd, env, stdio: 'inherit',
})
