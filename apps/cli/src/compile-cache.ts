/** Best-effort V8 compile cache activation for CLI entrypoints. */

import { enableCompileCache } from 'node:module'

/**
 * Enable Node's on-disk V8 compile cache when permitted by the environment.
 * Respects `NODE_DISABLE_COMPILE_CACHE` and `NODE_COMPILE_CACHE`, and ignores
 * failures (such as read-only cache directories) so CLI startup never aborts.
 * @param env - Environment mapping to inspect; defaults to `process.env`.
 */
export function enableCliCompileCache(env: NodeJS.ProcessEnv = process.env): void {
  if (env.NODE_DISABLE_COMPILE_CACHE) return
  const directory = env.NODE_COMPILE_CACHE || undefined
  try {
    enableCompileCache(directory)
  } catch (_error) {
    // Compile caching is a startup optimization; read-only or unavailable cache paths must not fail the CLI.
  }
}
