/** Extract protocol imports, projection keys and user commands without running their plugins. */

import ts from 'typescript'
import type { ContributionId, ContributionLink } from './contribution-model.ts'

/**
 * Record named protocol imports and explicit type references separately from service requirements.
 * @param owner - importing workspace package.
 * @param file - repository-relative source path.
 * @param text - TypeScript module text.
 * @param protocols - public module specifiers and their catalog definitions.
 * @returns one edge per target and import mode in this file.
 */
export function protocolImports(owner: string, file: string, text: string,
  protocols: ReadonlyMap<string, ContributionId>): ContributionLink[] {
  if (!text.includes('@deepseek-ai/dsh-llm') && !text.includes('@deepseek-ai/dsh-session')) return []
  const imports = new Map<ContributionId, Set<string>>()
  const references = new Map<ContributionId, Set<string>>()
  const source = ts.createSourceFile(file, text, ts.ScriptTarget.Latest)
  for (const statement of source.statements) {
    if (!ts.isImportDeclaration(statement) || !ts.isStringLiteral(statement.moduleSpecifier)) continue
    const clause = statement.importClause
    const names = clause?.namedBindings
    if (!clause || !names || !ts.isNamedImports(names)) continue
    const specifier = statement.moduleSpecifier.text
    const target = protocols.get(specifier)
    if (!target) continue
    for (const item of names.elements) {
      const typeOnly = clause.phaseModifier === ts.SyntaxKind.TypeKeyword || item.isTypeOnly
      if (!typeOnly && target.endsWith(':package:root')) continue
      const group = typeOnly ? references : imports
      const symbols = group.get(target) ?? new Set<string>()
      symbols.add((item.propertyName ?? item.name).text)
      group.set(target, symbols)
    }
  }
  const edges: ContributionLink[] = []
  for (const [relation, group] of [['imports', imports], ['references', references]] as const) {
    for (const [to, names] of group) {
      edges.push({ from: `${owner}:package:root`, relation, to, usage: { source: file, names: [...names].sort() } })
    }
  }
  return edges
}

interface SourceDefinition {
  kind: 'projection' | 'command'
  key: string
  description: string
}

function literal(object: ts.ObjectLiteralExpression, key: string): string | undefined {
  for (const member of object.properties) {
    if (ts.isPropertyAssignment(member) && ts.isIdentifier(member.name) && member.name.text === key
      && ts.isStringLiteralLike(member.initializer)) return member.initializer.text
  }
  return undefined
}

/**
 * Find projection objects and direct commands with literal names in one TypeScript module.
 * @param file - repository-relative module path.
 * @param text - module source.
 * @returns definitions identifiable without invoking factories or evaluating configuration.
 */
export function sourceDefinitions(file: string, text: string): SourceDefinition[] {
  if (!text.includes('stateVersion') && !text.includes('commands')) return []
  const source = ts.createSourceFile(file, text, ts.ScriptTarget.Latest)
  const result: SourceDefinition[] = []
  function visit(node: ts.Node): void {
    if (ts.isObjectLiteralExpression(node)) {
      const key = literal(node, 'key')
      if (key) {
        const names = new Set(node.properties.map(member => member.name?.getText(source)))
        if (['stateSchema', 'init', 'apply', 'stateVersion'].every(name => names.has(name))) {
          result.push({ kind: 'projection', key, description: `Session state for ${key}` })
        }
      }
    }
    if (ts.isCallExpression(node) && ts.isPropertyAccessExpression(node.expression)
      && node.expression.name.text === 'register' && ts.isPropertyAccessExpression(node.expression.expression)
      && node.expression.expression.name.text === 'commands') {
      const [arg] = node.arguments
      const key = arg && ts.isObjectLiteralExpression(arg) && literal(arg, 'name')
      if (key) result.push({ kind: 'command', key, description: `User command /${key}` })
    }
    ts.forEachChild(node, visit)
  }
  visit(source)
  return result
}
