/** Built-in component signatures for model instructions and submitted properties. */
import { BUILTIN_A2UI_COMPONENTS } from './compiler.ts'
import { resolveScopedPointer } from './pointer.ts'
import type { A2UIComponentType, A2UIValidationIssue } from './types.ts'

type Field = 'text' | 'number' | 'boolean' | 'json' | 'pointer' | readonly string[] | {
  readonly items: Fields
  readonly required?: string
}
type Fields = Readonly<Record<string, Field>>

const tone = ['default', 'secondary', 'muted', 'brand', 'success', 'warning', 'error'] as const
const align = ['start', 'center', 'end'] as const
const input = { bind: 'pointer', label: 'text', disabled: 'boolean' } as const
const numeric = { ...input, min: 'number', max: 'number', step: 'number' } as const
const keyed = { key: 'text', label: 'text' } as const
const records = { items: {} }
const definitions: Record<A2UIComponentType, Fields> = {
  Column: { gap: 'number', align: [...align, 'stretch'] },
  Row: { gap: 'number', align, justify: [...align, 'between'], wrap: 'boolean' },
  Grid: { columns: 'number', gap: 'number' },
  Card: { title: 'text', subtitle: 'text' },
  Section: { title: 'text', open: 'boolean' },
  Divider: { label: 'text' },
  Tabs: { title: 'text', tabs: { items: keyed, required: 'key' } },
  Modal: { title: 'text', open: 'boolean', bind: 'pointer' },
  List: { itemsPath: 'pointer', maxItems: 'number', newItem: 'json', removable: 'boolean' },
  Text: { text: 'text', variant: ['body', 'h1', 'h2', 'h3', 'h4', 'caption', 'mono'], tone },
  Markdown: { content: 'text' },
  Badge: { label: 'text', tone },
  Metric: { label: 'text', value: 'json', delta: 'text', tone },
  Progress: { value: 'number', max: 'number', label: 'text' },
  Status: { label: 'text', state: ['idle', 'done', 'warning', 'ongoing', 'error'] },
  Table: {
    columns: { items: { ...keyed, align: ['left', 'center', 'right'], sortable: 'boolean' }, required: 'key' },
    rows: records, rowsPath: 'pointer', searchable: 'boolean',
  },
  Chart: {
    chartType: ['bar', 'stackedBar', 'line', 'donut'], title: 'text', limit: 'number',
    series: { items: keyed, required: 'key' }, data: records,
  },
  Code: { code: 'text', language: 'text' },
  Diff: { oldText: 'text', newText: 'text', path: 'text' },
  Json: { value: 'json', dataPath: 'pointer' },
  Callout: { title: 'text', message: 'text', tone },
  Button: { label: 'text', variant: ['primary', 'outline', 'ghost'], disabled: 'boolean' },
  TextField: { ...input, placeholder: 'text', multiline: 'boolean' },
  NumberField: numeric,
  Slider: { ...numeric, unit: 'text' },
  CheckBox: input,
  Switch: input,
  ChoicePicker: { ...input, options: { items: { value: 'text', label: 'text' }, required: 'value' }, multiple: 'boolean' },
  DateTimeInput: { ...input, mode: ['date', 'time', 'datetime-local'] },
}

const catalog = new Map<string, Fields>(BUILTIN_A2UI_COMPONENTS.map(type => [type, definitions[type]]))

function signature(fields: Fields, required?: string): string {
  return Object.entries(fields).map(([key, field]) => {
    const prefix = key + (key === required ? '!' : '') + ':'
    if (typeof field === 'string') return prefix + field
    if (!('items' in field)) return prefix + field.join('|')
    return prefix + (field.required ? '[{' + signature(field.items, field.required) + '}]' : '[record]')
  }).join(',')
}

/**
 * Describe a built-in component in the same field order used by diagnostics.
 * @param type - Component name supplied by the author.
 * @returns The signature, or undefined for an unknown component.
 */
export function builtinComponentSignature(type: string): string | undefined {
  const fields = catalog.get(type)
  return fields && type + '(' + signature(fields) + ')'
}

function record(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value)
}

function expression(value: unknown): boolean {
  if (!record(value)) return false
  const size = Object.keys(value).length
  return (size === 1 && typeof value['path'] === 'string')
    || (size === 2 && typeof value['call'] === 'string' && Array.isArray(value['args']))
}

function validateFields(fields: Fields, props: Record<string, unknown>, path: string): A2UIValidationIssue | undefined {
  for (const [key, value] of Object.entries(props)) {
    const location = path + '.' + key
    const field = fields[key]
    if (field === undefined || !Object.hasOwn(fields, key)) {
      return { path: location, code: 'UNKNOWN_PROP', message: 'unsupported field. Available fields: ' + signature(fields) }
    }
    if (expression(value)) continue
    if (field === 'json' || field === 'text') continue
    if (field === 'pointer') {
      if (typeof value !== 'string' || resolveScopedPointer(value, '/') === null) {
        return { path: location, code: 'INVALID_POINTER', message: 'must be a JSON Pointer' }
      }
      continue
    }
    if (typeof field === 'string') {
      if (typeof value !== field) {
        return { path: location, code: 'INVALID_PROP', message: 'must be ' + field }
      }
    } else if ('items' in field) {
      if (!Array.isArray(value)) return { path: location, code: 'INVALID_PROP', message: 'must be an array' }
      for (const [index, item] of value.entries()) {
        const itemPath = location + '[' + String(index) + ']'
        if (!record(item)) return { path: itemPath, code: 'INVALID_PROP', message: 'must be a record' }
        if (!field.required || expression(item)) continue
        const id = item[field.required]
        if (!expression(id) && (typeof id !== 'string' || !id)) {
          return { path: itemPath + '.' + field.required, code: 'INVALID_PROP', message: 'must be a non-empty string' }
        }
        const issue = validateFields(field.items, item, itemPath)
        if (issue) return issue
      }
    } else if (typeof value !== 'string' || !field.includes(value)) {
      return { path: location, code: 'INVALID_PROP', message: 'must be one of ' + field.join(', ') }
    }
  }
  return undefined
}

/**
 * Check newly supplied built-in props. The protocol compiler owns component names and expressions.
 * @param type - Submitted component name.
 * @param props - Literal or expression-valued properties.
 * @param path - Argument location of the properties.
 * @returns First property issue, or undefined when the properties pass.
 */
export function validateBuiltinProps(type: string, props: Record<string, unknown>, path: string): A2UIValidationIssue | undefined {
  const fields = catalog.get(type)
  return fields && validateFields(fields, props, path)
}
