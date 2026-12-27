/** Feature stylesheets resolve design tokens from ui-theme or their own declarations. */
import { readFileSync } from 'node:fs'
import { expect, it } from 'vitest'
import { packageStylesheets, parseRules, varReferences, type CssRule } from './stylesheet-scan.ts'

const DESIGN_TOKEN = /^--(?:dsw-|ds-font-|dsh-font-)/

function declaredTokens(rules: CssRule[]): string[] {
  return rules.flatMap(rule => rule.declarations)
    .map(([property]) => property)
    .filter(property => DESIGN_TOKEN.test(property))
}

function missingTokens(css: string, theme: ReadonlySet<string>): string[] {
  const rules = parseRules(css)
  const local = new Set(declaredTokens(rules))
  return rules.flatMap(rule => rule.declarations)
    .flatMap(([, value]) => varReferences(value))
    .filter(name => DESIGN_TOKEN.test(name) && !theme.has(name) && !local.has(name))
}

it('reports missing tokens even with fallbacks and keeps local declarations in their own file', () => {
  const theme = new Set(['--dsw-theme'])
  expect(missingTokens(`
    .card { --dsw-local: var(--dsw-theme); }
    .label { color: var(--dsw-local); }
    /* --dsw-typo: transparent; */
    .error { color: var(--dsw-typo, var(--dsw-theme)); }
    .hint { color: var(--dsw-theme, var(--dsw-missing)); }
    .code { font-family: var(--dsh-font-missing, monospace); }
  `, theme)).toEqual(['--dsw-typo', '--dsw-missing', '--dsh-font-missing'])
  expect(missingTokens('.other { color: var(--dsw-local); }', theme)).toEqual(['--dsw-local'])
})

const files = packageStylesheets()
const themeDir = '/packages/client/ui-theme/src/styles/'
const theme = new Set(files.filter(file => file.includes(themeDir))
  .flatMap(file => declaredTokens(parseRules(readFileSync(file, 'utf8')))))

it.each(['client', 'experimental'])('resolves design and font tokens in %s feature stylesheets', (group) => {
  const features = files.filter(file => file.includes(`/packages/${group}/`) && !file.includes(themeDir))
  expect(theme.size).toBeGreaterThan(0)
  expect(features.length).toBeGreaterThan(0)
  const failures = features.flatMap(file =>
    missingTokens(readFileSync(file, 'utf8'), theme).map(name => `${file}: ${name}`))
  expect(failures, failures.join('\n')).toEqual([])
})
