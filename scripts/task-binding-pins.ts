/** Resolve pinned tool names only for the repository's SDK and headless fixtures. */
import { globSync, readFileSync } from 'node:fs'
import { basename, dirname, join, relative, resolve } from 'node:path'
import { parseSessionFixtureName, parseSnapshotManifest, parseToolSchemasSnapshot } from '@deepseek-ai/dsh-session-snapshot'

const root = resolve(import.meta.dirname, '..')
const read = (path: string) => readFileSync(resolve(root, path), 'utf8')

/**
 * Index shared header classes once per query, retaining explicit child overrides.
 * @returns Lookup by source file and zero-based header ordinal.
 */
export function bindingPins() {
  const scenarios = new Map<string, ReturnType<typeof parseSnapshotManifest>>()
  const pins = new Map<string, string>()
  const schemas = new Map<string, string[][]>()
  for (const file of globSync('snapshots/{session,sdk}/*/snapshot.yml', { cwd: root })) {
    const scenario = dirname(file)
    const manifest = parseSnapshotManifest(read(file), file)
    scenarios.set(scenario, manifest)
    if (manifest.header?.pin) {
      const key = `${manifest.composition}/${manifest.header.class}`
      if (pins.has(key)) throw new Error(`Duplicate header pin: ${key}`)
      pins.set(key, scenario)
    }
  }
  return (file: string, ordinal: number) => {
    const scenario = dirname(relative(root, resolve(file)))
    const manifest = scenarios.get(scenario)
    if (!manifest?.header || !/^session(?:\.\d+)?\.v4\.jsonl$/.test(basename(file))) return
    const pin = pins.get(`${manifest.composition}/${manifest.header.class}`)
    if (!pin) return
    const source = scenarios.get(pin)?.header?.toolSchemasSource
    const owner = source ? join(source.includes('/') ? 'snapshots' : dirname(pin), source) : pin
    const index = parseSessionFixtureName(basename(file))?.index
    const child = index && manifest.header.childToolSchemas?.includes(index)
    const path = child ? join(scenario, `tool-schemas.${index}.expected.json`) : join(owner, 'tool-schemas.expected.json')
    let sets = schemas.get(path)
    if (!sets) {
      const snapshot = parseToolSchemasSnapshot(read(path))
      sets = [snapshot.initial, ...snapshot.changes].map(set => set.map((item) => {
        if (!item || typeof item !== 'object' || !('name' in item) || typeof item.name !== 'string') {
          throw new Error(`Invalid tool schema in ${path}`)
        }
        return item.name
      }))
      schemas.set(path, sets)
    }
    const names = sets[ordinal] ?? (child ? undefined : sets[0])
    if (names) return { names, source: path.replaceAll('\\', '/') }
  }
}
