/** Synthetic tool arguments and independent Session expectations for offline A2UI evaluation. */
import type { A2UISurfaceCompileInput, A2UITreeComponentInput, A2UIFunctionName } from '@deepseek-ai/dsh-util-a2ui-protocol'

interface Sample {
  readonly prompt: string
  readonly tree: A2UITreeComponentInput
  readonly dataModel?: A2UISurfaceCompileInput['dataModel']
  readonly update?: Record<string, unknown>
  readonly expected: Record<string, unknown>
}

function display(prompt: string, type: string, props: Record<string, unknown>): Sample {
  return {
    prompt,
    tree: { type, props },
    expected: { components: [{ type, props }] },
  }
}

const columns = [{ key: 'item', label: 'Product' }, { key: 'price', label: 'Price' }]
const rows = [{ item: 'Tea', price: 12 }, { item: 'Coffee', price: 25 }]
const data = [{ label: 'Mon', value: 12 }, { label: 'Tue', value: 25 }]
const text = { type: 'Text', props: { text: 'Ready' } }

/** Fixed inputs exercise each task through render_ui and, for edits, update_ui. */
export const samples: readonly Sample[] = [
  display('Show Ready as text', 'Text', { text: 'Ready' }),
  display('Show a Beta badge', 'Badge', { label: 'Beta' }),
  display('Show 42 requests as a metric', 'Metric', { label: 'Requests', value: 42 }),
  display('Show progress of 3 out of 8', 'Progress', { value: 3, max: 8 }),

  display('Tabulate Tea at 12 and Coffee at 25', 'Table', { columns, rows }),
  display('Make the product table searchable', 'Table', { columns, rows, searchable: true }),
  display('Allow sorting products by price', 'Table', {
    columns: [{ key: 'item' }, { key: 'price', sortable: true }], rows,
  }),
  display('Right align product prices', 'Table', {
    columns: [{ key: 'item' }, { key: 'price', align: 'right' }], rows,
  }),
  {
    prompt: 'Bind the product table to /products',
    tree: { type: 'Table', props: { columns, rowsPath: '/products' } },
    dataModel: { products: rows },
    expected: { components: [{ type: 'Table', props: { columns, rowsPath: '/products' } }], dataModel: { products: rows } },
  },

  display('Plot Monday 12 and Tuesday 25 as bars', 'Chart', { chartType: 'bar', data }),
  display('Plot Monday 12 and Tuesday 25 as a line', 'Chart', { chartType: 'line', data }),
  display('Plot Monday 12 and Tuesday 25 as a donut', 'Chart', { chartType: 'donut', data }),
  {
    prompt: 'Place a Ready message in a Status card',
    tree: { type: 'Card', props: { title: 'Status' }, children: [text] },
    expected: { components: [{ type: 'Card', props: { title: 'Status' } }, text] },
  },

  display('Collect a name at /name', 'TextField', { bind: '/name', label: 'Name' }),
  display('Collect quantity from 1 to 10', 'NumberField', { bind: '/qty', min: 1, max: 10 }),
  display('Adjust volume from 0 to 100', 'Slider', { bind: '/volume', min: 0, max: 100 }),
  display('Collect consent at /consent', 'CheckBox', { bind: '/consent', label: 'Consent' }),
  display('Toggle alerts at /alerts', 'Switch', { bind: '/alerts', label: 'Alerts' }),

  {
    prompt: 'Rename the Ready panel to Overview',
    tree: text, update: { title: 'Overview' },
    expected: { title: 'Overview', revision: 2, components: [text] },
  },
  {
    prompt: 'Move the Ready panel to the sidebar',
    tree: text, update: { placement: 'sidebar' },
    expected: { placement: 'sidebar', revision: 2, components: [text] },
  },
  {
    prompt: 'Update the count from 1 to 2 and retain the unit',
    tree: { type: 'Metric', props: { value: { path: '/count' } } },
    dataModel: { count: 1, unit: 'items' },
    update: { dataPatches: [{ path: '/count', value: 2 }] },
    expected: { revision: 2, dataModel: { count: 2, unit: 'items' }, components: [{ type: 'Metric', props: { value: { path: '/count' } } }] },
  },
  ...['approve', 'cancel'].map(name => ({
    prompt: 'Provide a button to send ' + name,
    tree: { type: 'Button', props: { label: name }, action: { kind: 'event' as const, name } },
    expected: { components: [{ type: 'Button', action: { kind: 'event', name } }] },
  })),
]

/** Each expression has two independent expected results for changes to /quantity. */
export const calculations: readonly [string, A2UIFunctionName, number, number, number][] = [
  ['Double the quantity', 'mul', 2, 8, 20],
  ['Add a fee of 3', 'add', 3, 7, 13],
  ['Subtract a discount of 2', 'sub', 2, 2, 8],
  ['Halve the quantity', 'div', 2, 2, 5],
  ['Square the quantity', 'pow', 2, 16, 100],
]
