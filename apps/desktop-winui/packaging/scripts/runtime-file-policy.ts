/** Desktop-only omissions from already installed production npm packages. */

/** Runtime-resolved source entries retained for source and fallback launches. */
const RUNTIME_SOURCE_EXCEPTIONS = new Set([
  '@deepseek-ai/dsh-sandbox-windows-acl/src/runner.ts',
  '@deepseek-ai/dsh-subprocess/src/control.ts',
])

/** Whether a runtime-resolved source file must stay in the Desktop runtime. */
function retainsDeepseekSource(name: string, entry: string): boolean {
  return name === '@deepseek-ai/dsh' || RUNTIME_SOURCE_EXCEPTIONS.has(`${name}/${entry}`)
}

/** Compiled external packages whose shipped `src/` trees exist only for TypeScript sourcemaps or tests. */
const EXTERNAL_SOURCE_OMISSIONS = new Map<string, string>([
  ['openai', 'OpenAI SDK TypeScript source'],
  ['zod', 'Zod TypeScript source'],
  ['@anthropic-ai/sdk', 'Anthropic SDK TypeScript source'],
  ['minisearch', 'MiniSearch TypeScript source and tests'],
  ['sharp', 'Sharp native build source'],
])

/** Whether a path matches a named subdirectory or any entry inside it. */
function withinDirectory(entry: string, directory: string): boolean {
  return entry === directory || entry.startsWith(`${directory}/`)
}

/** Whether a filename is a license notice that must remain in packaged output. */
function isLicenseFile(file: string): boolean {
  return /^LICENSE(?:\.[a-z0-9]+)?$/iu.test(file)
}

/**
 * Identify build, diagnostic and other-platform files omitted from the immutable Desktop runtime.
 * Unrecognized assets and target runtime binaries are retained. Paths name the copied
 * node_modules tree, including nested package containers.
 * @param path - Path relative to the production node_modules directory.
 * @param target - Platform and architecture of the Electron Node runtime.
 * @param officeEngine - Engine selected from the installed kit manifest.
 * @returns Omission reason, or undefined when the entry must be copied.
 */
export function desktopRuntimeFileExclusion(
  path: string, target: { platform: NodeJS.Platform; arch: string }, officeEngine: string,
): string | undefined {
  const parts = path.split(/[\\/]/u)
  if (parts.some(part => ['.bin', '.pnpm', '.modules.yaml', '.pnpm-workspace-state-v1.json'].includes(part))) {
    return 'package-manager metadata'
  }
  const file = parts.at(-1)!
  if (/\.(?:[cm]?[jt]s|css)\.map$/u.test(file)) return 'source map'
  if (/\.d\.[cm]?ts$/u.test(file)) return 'TypeScript declaration'
  if (/\.tsbuildinfo$/u.test(file)) return 'TypeScript build cache'
  const packageParts = parts.slice(parts.lastIndexOf('node_modules') + 1)
  const nameParts = packageParts[0]?.startsWith('@') ? 2 : 1
  const name = packageParts.slice(0, nameParts).join('/')
  const entry = packageParts.slice(nameParts).join('/')
  const targetId = `${target.platform}-${target.arch}`
  if (/^(?:CHANGELOG|HISTORY)(?:\.(?:md|txt))?$/iu.test(entry)) return 'package changelog'
  if (name.startsWith('@deepseek-ai/')) {
    if (entry === 'README.zh.md') return 'localized package README'
    if (entry === 'README.i18n.yaml') return 'translation pairing record'
    if (/^src\/.*\.(?:ts|tsx)$/u.test(entry) && !retainsDeepseekSource(name, entry)) {
      return 'package TypeScript source'
    }
  }
  if (name === '@deepseek-ai/dsh-win32-process' && entry.startsWith('native/prebuilds/')) {
    const platform = packageParts[nameParts + 2]
    if (platform !== undefined && platform !== targetId) return 'dsh-win32-process other platform'
  }
  if (name === '@deepseek-ai/libreoffice-kit') {
    if (entry === 'frame-forwarding/README.zh.md') return 'localized package README'
    if (entry.startsWith('frame-forwarding/prebuilds/')) {
      const platform = packageParts[nameParts + 2]
      if (platform !== undefined && platform !== targetId) return 'LibreOffice frame-forwarding other platform'
      if (/\.(?:lib|a)$/u.test(file)) return 'LibreOffice frame-forwarding static SDK archive'
    }
  }
  if (name.startsWith('@deepseek-ai/libreoffice-kit-')) {
    if (name !== `@deepseek-ai/libreoffice-kit-${officeEngine}`) return 'LibreOffice other platform'
  }
  const sourceOmission = EXTERNAL_SOURCE_OMISSIONS.get(name)
  if (sourceOmission !== undefined && withinDirectory(entry, 'src')) return sourceOmission
  if (name === 'sharp' && withinDirectory(entry, 'install')) return 'Sharp native build script'
  if (name === '@js-temporal/polyfill' && withinDirectory(entry, 'lib')) return 'Temporal polyfill TypeScript source'
  if (name === 'undici' && withinDirectory(entry, 'docs')) return 'Undici documentation'
  if (name === 'qs' && (withinDirectory(entry, 'test') || withinDirectory(entry, '.github'))) {
    return 'qs tests and repository metadata'
  }
  if (name === 'koffi') {
    if (withinDirectory(entry, 'lib/native')) return 'Koffi C++ build source'
    if (withinDirectory(entry, 'doc')) return 'Koffi documentation'
    if (entry === 'cnoke.cjs') return 'Koffi native build tool'
    if (withinDirectory(entry, 'vendor/node-api-headers/def') || withinDirectory(entry, 'vendor/node-api-headers/include')) {
      return 'Koffi vendored native build headers'
    }
    if (entry.startsWith('vendor/') && /\.(?:h|hh|hpp|def|md)$/iu.test(file) && !isLicenseFile(file)) {
      return 'Koffi vendored native build headers'
    }
    if (/^src\/koffi\/(?:CMakeLists\.txt|src\/(?:abi(?:\/|$)|.*\.(?:cc|hh|inc|asm|S|def)$))/u.test(entry)) {
      return 'Koffi C++ build source'
    }
  }
  if (name === 'fs-ext' && /^build\/(?:Release|Debug)\/(?:obj(?:\/|$)|fs_ext\.(?:exp|lib|pdb|iobj|ipdb)$)/u.test(entry)) {
    return 'fs-ext compiler output'
  }
  if (name === 'fs-ext' && /^build\/(?:binding\.sln|config\.gypi|fs_ext\.vcxproj(?:\.filters)?)$/u.test(entry)) {
    return 'fs-ext build configuration'
  }
  if (name === '@mixmark-io/domino' && (withinDirectory(entry, 'test'))) return 'Domino test fixtures'
  if (name === '@mixmark-io/domino' && (withinDirectory(entry, '.yarn'))) return 'Domino development tooling'
  if (name === 'node-pty' && target.platform !== 'win32' && /^third_party\/conpty(?:\/|$)/u.test(entry)) {
    return 'node-pty Windows ConPTY sources'
  }
  if (name === 'node-pty' && entry.startsWith('prebuilds/')) {
    const platform = packageParts[nameParts + 1]
    if (platform !== undefined && platform !== targetId) return 'node-pty other platform'
    if (file.endsWith('.pdb')) return 'node-pty debug symbols'
  }
  if (name === '@koromix/koffi-win32-x64' && entry === 'win32_x64/koffi.lib') return 'Koffi import library'
  return undefined
}
