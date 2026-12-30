/** Verify session-insights defers loading @earendil-works/pi-ai/providers/all until first query or fallback read. */

import { describe, expect, it, vi } from 'vitest'

const loadTracker = vi.hoisted(() => ({ imports: 0 }))

vi.mock('@earendil-works/pi-ai/providers/all', async (importOriginal) => {
  loadTracker.imports += 1
  return await importOriginal<typeof import('@earendil-works/pi-ai/providers/all')>()
})

import {
  ensurePiAiCatalogPricing,
  isPiAiCatalogPricingLoaded,
  OFFICIAL_VERIFIED_PRICING,
  PI_AI_CATALOG_PRICING,
} from '../src/pricing-catalog.ts'
import { listEffectivePricingCatalog, resolveModelPricing } from '../src/pricing-engine.ts'

describe('session-insights lazy pricing catalog', () => {
  it('keeps @earendil-works/pi-ai/providers/all unloaded at import and for verified-tier reads', async () => {
    expect(loadTracker.imports).toBe(0)
    expect(isPiAiCatalogPricingLoaded()).toBe(false)

    expect(resolveModelPricing('deepseek', 'deepseek-flash', {
      asOfDay: '2026-12-25',
      nowMs: Date.parse('2026-12-25T12:00:00Z'),
      staleAfterDays: 90,
    }).sourceKind).toBe('official-verified')
    expect(listEffectivePricingCatalog()).toHaveLength(OFFICIAL_VERIFIED_PRICING.length)
    expect(loadTracker.imports).toBe(0)
    expect(isPiAiCatalogPricingLoaded()).toBe(false)

    // Concurrent async warmups share one singleflight dynamic import.
    const [first, second] = await Promise.all([ensurePiAiCatalogPricing(), ensurePiAiCatalogPricing()])
    expect(first).toBe(second)
    expect(first.length).toBeGreaterThan(0)
    expect(loadTracker.imports).toBe(1)
    expect(isPiAiCatalogPricingLoaded()).toBe(true)

    // PI_AI_CATALOG_PRICING materializes lazily over the cached rows.
    expect(PI_AI_CATALOG_PRICING.length).toBe(first.length)
    expect(loadTracker.imports).toBe(1)
  })
})
