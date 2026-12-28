/** Compare explicit WinUI RPC call sites with built Typert descriptors. */
import { readdirSync, readFileSync } from 'node:fs'
import { join, relative, resolve } from 'node:path'
import { collectEndpoints, findRemoteArtifacts } from './catalog.mjs'

const root = resolve(import.meta.dirname, '../../../..')
const source = join(root, 'apps/desktop-winui/src')
const endpoints = collectEndpoints(await findRemoteArtifacts(root))
const methods = new Map(endpoints.map(method => [method.endpoint, method]))
const calls = new Map()
const errors = []
const unresolved = []

function inspect(file) {
  const code = readFileSync(file, 'utf8')
  const constants = new Map()
  for (const [, name, value] of code.matchAll(/\bconst\s+string\s+(\w+)\s*=\s*"([^"]+)"/g)) {
    constants.set(name, value)
  }
  const pattern = /\.(CallRawAsync|CallAsync|OpenStreamAsync)(?:<[^()]+>)?\s*\(\s*(?:"([^"]+)"|(\w+))\s*,/g
  for (const match of code.matchAll(pattern)) {
    const [, action, literal, variable] = match
    const endpoint = literal ?? constants.get(variable)
    const line = code.slice(0, match.index).split('\n').length
    const location = relative(root, file).replaceAll('\\', '/') + ':' + line
    if (!endpoint) {
      unresolved.push({ location, variable })
      continue
    }
    if (endpoint.startsWith('$events/')) continue
    const method = methods.get(endpoint)
    const mode = action === 'OpenStreamAsync' ? 'stream' : 'unary'
    if (!method || method.mode !== mode) {
      errors.push({ endpoint, location, mode, expected: method?.mode ?? 'unknown' })
    }
    if (!calls.has(endpoint)) calls.set(endpoint, [])
    calls.get(endpoint).push(location)
  }
}

function scan(directory) {
  for (const entry of readdirSync(directory, { withFileTypes: true })) {
    if (entry.name === 'bin' || entry.name === 'obj') continue
    const file = join(directory, entry.name)
    if (entry.isDirectory()) scan(file)
    else if (entry.isFile() && file.endsWith('.cs') && !file.endsWith('.g.cs')) inspect(file)
  }
}

for (const project of ['Misi.Native.App', 'Misi.Native.Core']) scan(join(source, project))
const rows = endpoints.map(({ endpoint, mode, package: owner }) => ({
  endpoint, mode, owner, callSites: calls.get(endpoint) ?? [],
}))
const direct = rows.filter(row => row.callSites.length > 0).length
console.log(JSON.stringify({ declared: rows.length, direct, unresolved, errors, rows }, null, 2))
if (errors.length || !direct) process.exitCode = 1
