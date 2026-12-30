import { imports, publishImage } from './pe-imports.mjs'
import { execFileSync } from 'node:child_process'
import { createHash } from 'node:crypto'
import { mkdirSync, readFileSync, writeFileSync } from 'node:fs'
import { resolve } from 'node:path'

const root = resolve(import.meta.dirname, '..')
const target = 'x86_64-pc-windows-msvc'
const toolchain = '1.100.1'
const flags = '-C target-feature=+crt-static'
execFileSync('cargo', ['+' + toolchain, 'rustc', '--release', '--locked', '--offline', '--target', target,
  '--target-dir', 'target', '-p', 'dsh-kernel-ffi', '--', '-C', 'target-feature=+crt-static'], {
  cwd: root, stdio: 'inherit',
  env: { ...process.env, RUSTFLAGS: flags, CFLAGS_x86_64_pc_windows_msvc: '/MT' },
})

const dll = readFileSync(resolve(root, 'target', target, 'release', 'dsh_kernel.dll'))
const manifest = {
  abiVersion: 3, toolchain, target, size: dll.length,
  sha256: createHash('sha256').update(dll).digest('hex'),
  imports: imports(dll),
}
const output = resolve(root, '../../apps/desktop-winui/lib/native/win32-x64')
mkdirSync(output, { recursive: true })
publishImage(root, resolve(output, 'dsh_kernel.dll'), dll)
writeFileSync(resolve(output, 'dsh_kernel.json'), JSON.stringify(manifest, null, 2) + '\n')
console.log('PE32+ x64 static CRT check passed', manifest)
