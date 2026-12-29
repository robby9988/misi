/** Process-realm lazy access to Sharp's CommonJS-compatible entry. */

import type sharp from 'sharp'
import { createLazyRequire } from '@deepseek-ai/dsh-lazy-require'

const loadSharp = createLazyRequire<typeof sharp>('sharp', import.meta.url)
let configured: typeof sharp | undefined

/**
 * Bound the process-wide libvips operation cache on the first raster operation.
 * @returns the configured Sharp export, shared by all attachment transforms.
 */
export function requireSharp(): typeof sharp {
  if (configured === undefined) {
    const loaded = loadSharp()
    loaded.cache({ memory: 16, files: 16, items: 64 })
    configured = loaded
  }
  return configured
}
