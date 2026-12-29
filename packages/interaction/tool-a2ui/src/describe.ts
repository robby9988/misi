/** Focused model help, with examples kept out of the permanent prompt. */
import { defineTool, ToolArgsError } from '@deepseek-ai/dsh-tools'
import {
  BUILTIN_A2UI_COMPONENTS, BUILTIN_A2UI_FUNCTIONS, builtinComponentSignature,
  type A2UIComponentType, type A2UIFunctionName,
} from '@deepseek-ai/dsh-util-a2ui-protocol'

const ready = { type: 'Text', props: { text: 'Ready' } }
const children = [ready]
const examples: Record<A2UIComponentType, object> = {
  Column: { children },
  Row: { props: { wrap: true }, children },
  Grid: { props: { columns: 2 }, children },
  Card: { props: { title: 'Summary' }, children },
  Section: { props: { title: 'Details', open: true }, children },
  Divider: { props: { label: 'Next' } },
  Tabs: { props: { tabs: [{ key: 'summary', label: 'Summary' }] }, children: [{ ...ready, id: 'summary' }] },
  Modal: { props: { bind: '/open', title: 'Details' }, children },
  List: {
    props: { itemsPath: '/items', newItem: { name: '' }, removable: true, maxItems: 20 },
    children: [{ type: 'TextField', props: { bind: './name', label: 'Name' } }],
  },
  Text: { props: ready.props },
  Markdown: { props: { content: '**Ready**' } },
  Badge: { props: { label: 'New', tone: 'brand' } },
  Metric: { props: { label: 'Total', value: { call: 'mul', args: [{ path: '/quantity' }, 2] } } },
  Progress: { props: { value: 3, max: 8 } },
  Status: { props: { label: 'Complete', state: 'done' } },
  Table: { props: { columns: [{ key: 'price', sortable: true }], rows: [{ price: 12 }], searchable: true } },
  Chart: { props: { chartType: 'line', data: [{ label: 'Mon', value: 12 }, { label: 'Tue', value: 25 }] } },
  Code: { props: { code: '1 + 2', language: 'js' } },
  Diff: { props: { path: 'notes.txt', oldText: 'Draft', newText: 'Final' } },
  Json: { props: { dataPath: '/items' } },
  Callout: { props: { message: 'Review changes', tone: 'warning' } },
  Button: { props: { label: 'Submit' }, action: { kind: 'event', name: 'submit', includePaths: ['/quantity'] } },
  TextField: { props: { label: 'Name', bind: '/name' } },
  NumberField: { props: { label: 'Quantity', bind: '/quantity', min: 1 } },
  Slider: { props: { label: 'Volume', bind: '/volume', min: 0, max: 100 } },
  CheckBox: { props: { label: 'Confirm', bind: '/confirmed' } },
  Switch: { props: { label: 'Alerts', bind: '/alerts' } },
  ChoicePicker: { props: { label: 'Size', bind: '/size', options: [{ value: 'S' }, { value: 'M' }] } },
  DateTimeInput: { props: { label: 'Day', bind: '/day', mode: 'date' } },
}

const parameters: Record<A2UIFunctionName, string> = {
  add: 'a,b', sub: 'a,b', mul: 'a,b', div: 'a,b', mod: 'a,b', pow: 'base,exponent',
  min: '...numbers', max: '...numbers', abs: 'number', round: 'number', floor: 'number', ceil: 'number',
  clamp: 'number,low,high', eq: 'a,b', neq: 'a,b', gt: 'a,b', gte: 'a,b', lt: 'a,b', lte: 'a,b',
  and: '...conditions', or: '...conditions', not: 'condition', if: 'condition,then,else', coalesce: '...values',
  concat: '...values', formatString: 'template,...values', formatNumber: 'number,digits?', formatPercent: 'ratio,digits?',
  upper: 'text', lower: 'text', trim: 'text', contains: 'textOrArray,value', length: 'textOrArray',
  count: 'arrayOrObject', sum: 'numbers', avg: 'numbers', at: 'collection,indexOrKey',
  filterEq: 'records,key,value', filterContains: 'records,key,substring',
  required: 'value', regex: 'text,pattern', email: 'text', range: 'number,low,high',
  minLength: 'textOrArray,min', maxLength: 'textOrArray,max',
}

const expressionGuide = [
  'Use {"path":"/quantity"} to read dataModel. Nest {"call":"mul","args":[{"path":"/quantity"},12]} in props or checks.',
  'Put visible and checks beside props. Example: {"visible":{"path":"/enabled"},"checks":[{"condition":{"call":"required","args":[{"path":"/name"}]},"message":"Enter a name"}]}',
  'Set Button props.disabled to a condition. For local resets use action {"kind":"setData","patches":[{"path":"/quantity","value":2}]}. All values read the pre-click model.',
  'Initialize List itemsPath with an array. newItem supplies the add-row template, removable enables deletion, and ./field addresses each row.',
  ...Array.from(BUILTIN_A2UI_FUNCTIONS, name => name + '(' + parameters[name] + ')'),
]

/** Model-facing lookup for selected built-in components. */
export const describeUiTool = defineTool({
  name: 'describe_ui',
  description: 'Look up built-in component signatures and example tree nodes before using render_ui or update_ui.',
  loading: { mode: 'on-demand', summary: 'Look up A2UI component fields and examples.' },
  parameters: {
    components: { type: 'array', items: { type: 'string' }, description: 'Component names, e.g. Table and Slider.' },
    expressions: { type: 'boolean', description: 'Include local function signatures, visibility, validation, reset and list editing examples.' },
  },
  output: {
    schema: { type: 'array', items: { type: 'string' } },
    render: (_args, lines) => [{ type: 'text', text: lines.join('\n') }],
  },
  execute({ components = [], expressions }) {
    if (!components.length && !expressions) throw new ToolArgsError(['Choose components or request expressions.'])
    const selected = BUILTIN_A2UI_COMPONENTS.filter(type => components.includes(type))
    if (selected.length !== new Set(components).size) {
      throw new ToolArgsError(['Choose components from: ' + BUILTIN_A2UI_COMPONENTS.join(', ')])
    }
    const lines = selected.map((type) => {
      const signature = builtinComponentSignature(type)
      if (signature === undefined) throw new Error('Missing built-in signature for ' + type)
      return `${signature} ${JSON.stringify({ type, ...examples[type] })}`
    })
    if (expressions) lines.push(...expressionGuide)
    return Promise.resolve(lines)
  },
})
