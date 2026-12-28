/** Focused model help, with examples kept out of the permanent prompt. */
import { defineTool, ToolArgsError } from '@deepseek-ai/dsh-tools'
import { BUILTIN_A2UI_COMPONENTS, builtinComponentSignature, type A2UIComponentType } from '@deepseek-ai/dsh-util-a2ui-protocol'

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
  List: { props: { itemsPath: '/items' }, children: [{ type: 'Text', props: { text: { path: './name' } } }] },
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

/** Model-facing lookup for selected built-in components. */
export const describeUiTool = defineTool({
  name: 'describe_ui',
  description: 'Look up built-in component signatures and example tree nodes before using render_ui or update_ui.',
  loading: { mode: 'on-demand', summary: 'Look up A2UI component fields and examples.' },
  parameters: {
    components: { type: 'array', required: true, items: { type: 'string' }, description: 'Component names, e.g. Table and Slider.' },
  },
  output: {
    schema: { type: 'array', items: { type: 'string' } },
    render: (_args, lines) => [{ type: 'text', text: lines.join('\n') }],
  },
  execute({ components }) {
    if (!components.length) throw new ToolArgsError(['components must contain at least one name'])
    const selected = BUILTIN_A2UI_COMPONENTS.filter(type => components.includes(type))
    if (selected.length !== new Set(components).size) {
      throw new ToolArgsError(['Choose components from: ' + BUILTIN_A2UI_COMPONENTS.join(', ')])
    }
    return Promise.resolve(selected.map((type) => {
      const signature = builtinComponentSignature(type) ?? type
      return `${signature} ${JSON.stringify({ type, ...examples[type] })}`
    }))
  },
})
