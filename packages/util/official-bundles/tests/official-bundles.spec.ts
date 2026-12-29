/** Shipped profile templates, and the offline catalogs that do not depend on installed provider packages or registry requests. */

import { describe, expect, it } from 'vitest'
import {
  EXPERIMENTAL_BUNDLES, HIDDEN_BUNDLES, MORE_BUNDLES,
  OFFICIAL_ON_DEMAND_CATALOG, ON_DEMAND_BUNDLES, OPTIONAL_BUNDLES, PROFILE_TEMPLATES, RETIRED_BUNDLES,
} from '../src/index.ts'

describe('Official catalogs', () => {
  it('offers exactly the two native subagent integrations on demand', () => {
    expect(ON_DEMAND_BUNDLES).toEqual(['@deepseek-ai/dsh-subagent-claude-code', '@deepseek-ai/dsh-subagent-codex'])
  })

  it('embeds offline localized metadata for each on-demand bundle in list order', () => {
    expect(OFFICIAL_ON_DEMAND_CATALOG.map(entry => entry.packageName)).toEqual(ON_DEMAND_BUNDLES)
    for (const entry of OFFICIAL_ON_DEMAND_CATALOG) {
      expect(entry.meta.icon).toMatch(/^data:image\/svg\+xml;base64,/)
      for (const text of [entry.meta.title, entry.meta.description]) {
        expect(text.en).toMatch(/\S/)
        expect(text.zh).toMatch(/\S/)
      }
      expect(entry).not.toHaveProperty('version')
    }
  })
})

describe('Optional bundles', () => {
  it('retires removed frontend bundles and keeps shipped experimental bundles off default templates', () => {
    const officeFrames = '@deepseek-ai/dsh-office-frame-forwarding-bundle'
    expect(RETIRED_BUNDLES.has(officeFrames)).toBe(false)
    expect(OPTIONAL_BUNDLES).toContain(officeFrames)
    const timeline = '@deepseek-ai/dsh-timeline'
    expect(OPTIONAL_BUNDLES).toContain(timeline)
    expect(MORE_BUNDLES).toContain(timeline)
    expect(EXPERIMENTAL_BUNDLES.has(timeline)).toBe(true)
    expect(HIDDEN_BUNDLES.has(timeline)).toBe(false)
    for (const template of Object.values(PROFILE_TEMPLATES)) {
      expect(template.bundles).not.toContain(timeline)
    }
  })
})

describe('Shipped profile templates', () => {
  it('stack each mode bundle on base except the standalone minimal SDK', () => {
    expect(PROFILE_TEMPLATES).toEqual({
      headless: { bundles: ['@deepseek-ai/dsh-base', '@deepseek-ai/dsh-headless'] },
      sdk: { bundles: ['@deepseek-ai/dsh-base', '@deepseek-ai/dsh-sdk-app'] },
      'sdk-minimal': { bundles: ['@deepseek-ai/dsh-sdk-minimal'] },
    })
  })
})
