/** Desktop resource locations and signing-aware verification for the shared runtime builder. */

import { readFileSync, writeFileSync } from 'node:fs'
import { join } from 'node:path'
import { preparePrimaryRuntime as preparePayload, smokePrimaryRuntime as smokePayload } from '../../../../scripts/primary-runtime/prepare.ts'
import { parsePrimaryRuntime, workspaceDependencyPaths } from '../../../../packages/skill/tool-workspace-dependencies/src/index.ts'
import { scrubWindowsSigningEnvironment } from './windows-sign.mjs'
import { paths } from './paths.ts'

/** Stage and execute the pinned Windows interpreters before installing production packages. */
export async function preparePrimaryRuntime(): Promise<void> {
  const { version } = JSON.parse(readFileSync(new URL('../../package.json', import.meta.url), 'utf8'))
  await preparePayload({ target: 'win-x64', output: paths.runtime, cache: paths.downloads, version })
  const root = join(paths.runtime, 'primary-runtime')
  smokePrimaryRuntime(root)
  const { node, pnpm } = parsePrimaryRuntime(JSON.parse(readFileSync(join(root, 'runtime.json'), 'utf8')))
  writeFileSync(join(paths.runtime, 'versions.json'), JSON.stringify({ schemaVersion: 1, node, pnpm }, null, 2) + '\n')
}

/**
 * Verify Desktop's complete payload after preparation.
 * @param root - Final payload directory, including any platform signatures.
 */
export function smokePrimaryRuntime(root: string): void {
  const manifest = parsePrimaryRuntime(JSON.parse(readFileSync(join(root, 'runtime.json'), 'utf8')))
  if (manifest.platform !== process.platform || manifest.arch !== process.arch) throw new Error('Expected a native Windows x64 runtime')
  if (Object.keys(manifest.pythonPackages).length === 0) throw new Error('primary runtime: missing Python distribution versions; prepare the payload before running its smoke checks.')
  const entries = workspaceDependencyPaths(root, manifest)
  if (entries.node === undefined || entries.pnpm === undefined) throw new Error('primary runtime: the Desktop payload must declare node and pnpm components.')
  smokePayload(root, scrubWindowsSigningEnvironment(process.env))
}

if (import.meta.main) await preparePrimaryRuntime()
