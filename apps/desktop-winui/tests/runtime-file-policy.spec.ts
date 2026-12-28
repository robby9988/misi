import { cpSync, existsSync, mkdirSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { join, relative } from 'node:path'
import { expect, it } from 'vitest'
import { desktopRuntimeFileExclusion } from '../packaging/scripts/runtime-file-policy.ts'
import { verifyDesktopRuntime, writeDesktopRuntime } from '../packaging/src/runtime-tree.ts'
import { runtimeFixture } from './runtime-fixture.ts'

const windows = { platform: 'win32' as const, arch: 'x64' }

it('omits development artifacts while preserving executable modules, assets and license files', async () => {
  const root = mkdtempSync(join(tmpdir(), 'desktop-file-policy-'))
  const source = join(root, 'source')
  const output = join(root, 'output')
  const removed = [
    'example/index.d.ts', 'example/index.d.mts', 'example/index.d.cts',
    'example/index.js.map', 'example/index.mjs.map', 'example/index.cjs.map',
    'example/style.css.map', 'example/index.d.ts.map', 'example/index.d.mts.map',
    'example/index.d.cts.map', 'example/tsconfig.tsbuildinfo',
    'fs-ext/build/Release/obj/fs_ext/native.obj', 'fs-ext/build/Release/fs_ext.pdb',
    'fs-ext/build/Release/fs_ext.lib', 'fs-ext/build/Release/fs_ext.exp',
    'fs-ext/build/Release/fs_ext.iobj', 'fs-ext/build/Release/fs_ext.ipdb',
    'fs-ext/build/binding.sln', 'fs-ext/build/config.gypi',
    'fs-ext/build/fs_ext.vcxproj', 'fs-ext/build/fs_ext.vcxproj.filters',
    'node-pty/prebuilds/win32-arm64/conpty.node',
    'node-pty/prebuilds/linux-x64/pty.node', 'node-pty/prebuilds/darwin-x64/pty.node',
    'node-pty/prebuilds/win32-x64/conpty.pdb',
    '@koromix/koffi-win32-x64/win32_x64/koffi.lib',
    '@mixmark-io/domino/test/entities.html',
    '@mixmark-io/domino/.yarn/plugins/@yarnpkg/plugin-version.cjs',
    '@mixmark-io/domino/.yarn/versions/release.yml',
    '@deepseek-ai/libreoffice-kit-wasm/assets/soffice.data',
    '@deepseek-ai/libreoffice-kit-darwin-arm64/bin/dsoffice',
    '.modules.yaml', '.pnpm-workspace-state-v1.json', '.bin/tool', '.pnpm/cache',
    '@deepseek-ai/dsh/README.zh.md', '@deepseek-ai/dsh/README.i18n.yaml',
    '@deepseek-ai/dsh-session/src/index.ts', '@deepseek-ai/dsh-client-ui-chat/src/client/Page.tsx',
  ]
  const retained = [
    'example/index.js', 'example/index.cjs', 'example/index.mjs', 'example/worker.js',
    'example/source.ts', 'example/src/entry.ts', 'example/test/runtime-fixture.json',
    'example/locale.json', 'example/data.map', 'example/module.wasm',
    'example/package.json', 'example/LICENSE', 'example/NOTICE', 'example/README.md',
    'example/native.lib', 'example/native.obj', 'example/symbols.pdb',
    'fs-ext/build/Release/fs_ext.node', 'fs-ext/build/Release/runtime.dll',
    'node-pty/prebuilds/win32-x64/conpty.node',
    'node-pty/prebuilds/win32-x64/conpty_console_list.node',
    'node-pty/prebuilds/win32-x64/conpty/conpty.dll',
    'node-pty/prebuilds/win32-x64/conpty/OpenConsole.exe',
    'node-pty/third_party/conpty/win10-x64/OpenConsole.exe',
    '@koromix/koffi-win32-x64/win32_x64/koffi.node',
    '@mixmark-io/domino/lib/HTMLParser.js', '@mixmark-io/domino/lib/EntityParser.js',
    '@mixmark-io/domino/LICENSE', '@mixmark-io/domino/package.json',
    'example/.yarn/runtime.cjs', '@mixmark-io/domino/.yarn-data.json',
    '@img/sharp-win32-x64/lib/libvips-42.dll',
    '@deepseek-ai/libreoffice-kit-win32-x64/bin/dsoffice.exe',
    '@deepseek-ai/libreoffice-kit-win32-x64/sources/core-source.json',
    '@deepseek-ai/libreoffice-kit-win32-x64/licenses/MPL-2.0.txt',
    '@deepseek-ai/dsh/lib/index.js', '@deepseek-ai/dsh/lib/bin.js',
    '@deepseek-ai/dsh-session/lib/index.js',
    '@deepseek-ai/dsh/src/bin.ts', '@deepseek-ai/dsh/docs/architecture.md',
    '@deepseek-ai/dsh/docs/upgrade-guide/v0.2.0/example/guide.md',
    '@deepseek-ai/dsh/README.md', '@deepseek-ai/dsh/src/sdk-source.cordis.patch.yml',
    '@deepseek-ai/dsh-sandbox-windows-acl/src/runner.ts',
    '@deepseek-ai/dsh-subprocess/src/control.ts',
    '@deepseek-ai/dsh-base/cordis.patch.yml',
    '@deepseek-ai/dsh-a2ui/locale/en.json',
    '@deepseek-ai/dsh-agent-preset/skills/dsh-doc/references/locate-docs.md',
    '@deepseek-ai/dsh-sandbox-windows-acl/assets/diagnose-windows-sandbox-acl/SKILL.md',
    '@deepseek-ai/dsh-win32-process/native/prebuilds/win32-x64/dsh_windows_job.node',
  ]
  try {
    const runtime = runtimeFixture(source)
    const modules = join(source, 'node_modules')
    for (const path of [...removed, ...retained]) {
      mkdirSync(join(modules, path, '..'), { recursive: true })
      writeFileSync(join(modules, path), `payload:${path}`)
    }
    cpSync(modules, join(output, 'node_modules'), {
      recursive: true, dereference: true,
      filter: path => desktopRuntimeFileExclusion(relative(modules, path), windows, 'win32-x64') === undefined,
    })
    for (const path of removed) expect(existsSync(join(output, 'node_modules', path)), path).toBe(false)
    for (const path of retained) expect(readFileSync(join(output, 'node_modules', path), 'utf8'), path).toBe(`payload:${path}`)
    const sealed = writeDesktopRuntime(output, runtime.release, runtime.sharedPackages.map(entry => entry.name))
    expect(await verifyDesktopRuntime(output, runtime.release.version)).toEqual(sealed)
    expect(readFileSync(join(modules, removed[0]!), 'utf8')).toBe(`payload:${removed[0]}`)
  } finally {
    rmSync(root, { recursive: true, force: true })
  }
})

it('applies package-specific rules inside scoped and nested dependency containers', () => {
  expect(desktopRuntimeFileExclusion('outer/node_modules/@mixmark-io/domino/test/data.html', windows, 'win32-x64')).toBeDefined()
  expect(desktopRuntimeFileExclusion('outer/node_modules/@mixmark-io/domino/.yarn/plugin.cjs', windows, 'win32-x64')).toBeDefined()
  expect(desktopRuntimeFileExclusion('@mixmark-io/domino/.yarn', windows, 'win32-x64')).toBeDefined()
  expect(desktopRuntimeFileExclusion('outer\\node_modules\\node-pty\\prebuilds\\win32-arm64\\conpty.node', windows, 'win32-x64')).toBeDefined()
  expect(desktopRuntimeFileExclusion('outer/node_modules/unrelated/test/data.html', windows, 'win32-x64')).toBeUndefined()
  expect(desktopRuntimeFileExclusion('outer/fs-ext/build/Release/fs_ext.lib', windows, 'win32-x64')).toBeUndefined()
  expect(desktopRuntimeFileExclusion('outer/node_modules/@deepseek-ai/dsh-session/src/index.ts', windows, 'win32-x64')).toBe('package TypeScript source')
  expect(desktopRuntimeFileExclusion('@deepseek-ai/dsh-client-ui-chat/src/client/Page.tsx', windows, 'win32-x64')).toBe('package TypeScript source')
  expect(desktopRuntimeFileExclusion('outer/node_modules/@deepseek-ai/dsh/README.zh.md', windows, 'win32-x64')).toBe('localized package README')
  expect(desktopRuntimeFileExclusion('@deepseek-ai/dsh/README.i18n.yaml', windows, 'win32-x64')).toBe('translation pairing record')
  expect(desktopRuntimeFileExclusion('@deepseek-ai/dsh/README.md', windows, 'win32-x64')).toBeUndefined()
  expect(desktopRuntimeFileExclusion('@deepseek-ai/dsh/docs/architecture.md', windows, 'win32-x64')).toBeUndefined()
  expect(desktopRuntimeFileExclusion('@deepseek-ai/dsh/src/bin.ts', windows, 'win32-x64')).toBeUndefined()
  expect(desktopRuntimeFileExclusion('@deepseek-ai/dsh-sandbox-windows-acl/src/runner.ts', windows, 'win32-x64')).toBeUndefined()
  expect(desktopRuntimeFileExclusion('@deepseek-ai/dsh-subprocess/src/control.ts', windows, 'win32-x64')).toBeUndefined()
  expect(desktopRuntimeFileExclusion('@deepseek-ai/dsh-base/cordis.patch.yml', windows, 'win32-x64')).toBeUndefined()
  expect(desktopRuntimeFileExclusion('@deepseek-ai/dsh-agent-preset/skills/dsh-doc/references/locate-docs.md', windows, 'win32-x64')).toBeUndefined()
  expect(desktopRuntimeFileExclusion('@deepseek-ai/dsh-a2ui/locale/en.json', windows, 'win32-x64')).toBeUndefined()
  expect(desktopRuntimeFileExclusion('@deepseek-ai/dsh-host-webserver/node_modules/negotiator/src/index.ts', windows, 'win32-x64')).toBeUndefined()
  expect(desktopRuntimeFileExclusion('example/src/entry.ts', windows, 'win32-x64')).toBeUndefined()
})

it('retains native prebuilds for the selected macOS architecture', () => {
  const mac = { platform: 'darwin' as const, arch: 'arm64' }
  expect(desktopRuntimeFileExclusion('node-pty/prebuilds/darwin-arm64/pty.node', mac, 'darwin-arm64')).toBeUndefined()
  expect(desktopRuntimeFileExclusion('node-pty/prebuilds/darwin-x64/pty.node', mac, 'darwin-arm64')).toBeDefined()
  expect(desktopRuntimeFileExclusion('node-pty/prebuilds/win32-x64/conpty.node', mac, 'darwin-arm64')).toBeDefined()
})

it.each([
  ['darwin', 'arm64'], ['darwin', 'x64'],
  ['linux', 'arm64'], ['linux', 'x64'],
  ['win32', 'arm64'], ['win32', 'x64'],
] as const)('copies ConPTY sources only for Windows targets (%s/%s)', (platform, arch) => {
  const root = mkdtempSync(join(tmpdir(), 'desktop-conpty-policy-'))
  try {
    const source = join(root, 'source')
    const output = join(root, 'output')
    const prefixes = ['', '@example/outer/node_modules/']
    const conpty = ['arm64', 'x64'].flatMap(cpu => ['conpty.dll', 'OpenConsole.exe'].map(
      file => `node-pty/third_party/conpty/1.25.260303002/win10-${cpu}/${file}`,
    ))
    const native = platform === 'win32'
      ? ['conpty.node', 'conpty_console_list.node', 'conpty/conpty.dll', 'conpty/OpenConsole.exe']
      : ['pty.node', 'spawn-helper']
    const retained = [
      ...native.map(file => `node-pty/prebuilds/${platform}-${arch}/${file}`),
      ...native.map(file => `node-pty/build/Release/${file}`),
      'node-pty/lib/index.js', 'node-pty/LICENSE',
      'node-pty/third_party/conpty-notes/README.md', 'node-pty/third_party/conpty.dll',
      'other/third_party/conpty/conpty.dll',
    ]
    for (const prefix of prefixes) {
      for (const path of [...conpty, ...retained]) {
        mkdirSync(join(source, prefix, path, '..'), { recursive: true })
        writeFileSync(join(source, prefix, path), `payload:${prefix}${path}`)
      }
    }
    cpSync(source, output, {
      recursive: true, dereference: true,
      filter: (path) => {
        const entry = relative(source, path)
        return desktopRuntimeFileExclusion(
          platform === 'win32' ? entry.replaceAll('/', '\\') : entry,
          { platform, arch }, `${platform}-${arch}`,
        ) === undefined
      },
    })
    for (const prefix of prefixes) {
      expect(existsSync(join(output, prefix, 'node-pty/third_party/conpty'))).toBe(platform === 'win32')
      for (const path of conpty) {
        expect(existsSync(join(output, prefix, path)), `${prefix}${path}`).toBe(platform === 'win32')
      }
      for (const path of [...retained, ...(platform === 'win32' ? conpty : [])]) {
        expect(readFileSync(join(output, prefix, path), 'utf8')).toBe(`payload:${prefix}${path}`)
      }
      for (const path of conpty) {
        expect(readFileSync(join(source, prefix, path), 'utf8')).toBe(`payload:${prefix}${path}`)
      }
    }
  } finally {
    rmSync(root, { recursive: true, force: true })
  }
})

it.each([
  ['linux', 'x64', 'linux-x64'],
  ['linux', 'arm64', 'wasm'],
  ['freebsd', 'x64', 'wasm'],
] as const)('retains only the selected Office engine for %s/%s', (platform, arch, engine) => {
  for (const candidate of ['linux-x64', 'darwin-arm64', 'wasm']) {
    const omitted = desktopRuntimeFileExclusion(
      `@deepseek-ai/libreoffice-kit-${candidate}/prebuilds.json`, { platform, arch }, engine,
    )
    expect(omitted === undefined).toBe(candidate === engine)
  }
})
