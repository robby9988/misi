// @vitest-environment jsdom
import { cleanup, fireEvent, render, screen } from '@testing-library/react'
import { useState, type ReactNode } from 'react'
import { afterEach, expect, it, vi } from 'vitest'
import type { PluginTabProps } from '@deepseek-ai/dsh-client-ui-plugin-manager/client'
import { ConnectorsTab, type ConnectorsActionOwnerProps, type ConnectorsTabProps } from '../src/client/ConnectorsTab.tsx'
import type { CustomServersOwnerProps } from '../src/client/CustomServersSection.tsx'
import { en, type ConnectorsLocaleKey } from '../src/client/locales.ts'

afterEach(cleanup)

function translator(dictionary: Record<ConnectorsLocaleKey, string>): ConnectorsTabProps['t'] {
  return ((key: ConnectorsLocaleKey, params?: Record<string, string>): string =>
    Object.entries(params ?? {}).reduce<string>((text, [name, value]) => text.replaceAll(`{${name}}`, value), dictionary[key])) as ConnectorsTabProps['t']
}

function renderTab() {
  // The custom servers section, reduced to a button that asks the tab for one server's page from its list and for the
  // list from a page, and the tab's actions, reduced to a button that asks for the form of a new server.
  const renderSlot = vi.fn((_name: string, owner: ConnectorsActionOwnerProps | CustomServersOwnerProps) => {
    if (!('view' in owner)) return <button type="button" data-actions-slot="" onClick={() => { owner.setView({ kind: 'new' }) }}>add</button>
    return owner.view.kind === 'list'
      ? <button type="button" data-custom-servers-slot="list" onClick={() => { owner.setView({ kind: 'server', id: 'mcp-server-docs' }) }}>docs</button>
      : <button type="button" data-custom-servers-slot={owner.view.kind} onClick={() => { owner.setView({ kind: 'list' }) }}>done</button>
  })
  const actions = {
    renderSlot,
    openPage: vi.fn<PluginTabProps['openPage']>(),
    closePage: vi.fn<PluginTabProps['closePage']>(),
  }
  const props = { t: translator(en), ...actions } as ConnectorsTabProps
  // The Plugins page, reduced to the key of the tab's own page: it passes back the key the tab opened until the tab closes it.
  function PluginsPage(): ReactNode {
    const [page, setPage] = useState<string>()
    return (
      <ConnectorsTab {...props} page={page} openPage={(key) => { actions.openPage(key); setPage(key) }}
        closePage={() => { actions.closePage(); setPage(undefined) }} />
    )
  }
  render(<PluginsPage />)
  return { actions }
}

const setView = expect.any(Function) as ConnectorsActionOwnerProps['setView']

it('shows the custom servers section under the first heading, with its actions beside that heading', () => {
  const { actions } = renderTab()
  expect(actions.renderSlot).toHaveBeenCalledWith('connectors.custom', { view: { kind: 'list' }, setView })
  expect(actions.renderSlot).toHaveBeenCalledWith('connectors.actions', { setView })
  expect(document.querySelector('[data-connectors] [data-custom-servers-slot="list"]')).not.toBeNull()
  // The actions share the first heading's row.
  expect(screen.getByRole('heading', { name: en['custom.title'] }).parentElement?.querySelector('[data-actions-slot]')).not.toBeNull()
})

it('opens a custom server’s page as a page of its own on the Plugins page, shows only the section there, and closes it once the section asks for the list', () => {
  const { actions } = renderTab()
  fireEvent.click(screen.getByRole('button', { name: 'docs' }))
  expect(actions.openPage).toHaveBeenCalledExactlyOnceWith('server:mcp-server-docs')
  expect(actions.renderSlot).toHaveBeenLastCalledWith('connectors.custom', { view: { kind: 'server', id: 'mcp-server-docs' }, setView })
  expect(screen.queryByRole('heading', { name: en['custom.title'] })).toBeNull()
  expect(document.querySelector('[data-actions-slot]')).toBeNull()
  expect(document.querySelector('[data-connectors] [data-custom-servers-slot="server"]')).not.toBeNull()
  // The Plugins page draws the way back; the tab adds no button of its own.
  expect(screen.getAllByRole('button')).toHaveLength(1)
  fireEvent.click(screen.getByRole('button', { name: 'done' }))
  expect(actions.closePage).toHaveBeenCalledOnce()
  expect(screen.getByRole('heading', { name: en['custom.title'] })).toBeTruthy()
  expect(document.querySelector('[data-custom-servers-slot="list"]')).not.toBeNull()
})

it('opens the form of a new server as a page of its own once an action asks for it, and shows its actions again after the page closes', () => {
  const { actions } = renderTab()
  fireEvent.click(screen.getByRole('button', { name: 'add' }))
  expect(actions.openPage).toHaveBeenCalledExactlyOnceWith('new')
  expect(actions.renderSlot).toHaveBeenLastCalledWith('connectors.custom', { view: { kind: 'new' }, setView })
  expect(screen.queryByRole('heading', { name: en['custom.title'] })).toBeNull()
  expect(document.querySelector('[data-actions-slot]')).toBeNull()
  expect(document.querySelector('[data-connectors] [data-custom-servers-slot="new"]')).not.toBeNull()
  fireEvent.click(screen.getByRole('button', { name: 'done' }))
  expect(actions.closePage).toHaveBeenCalledOnce()
  expect(document.querySelector('[data-actions-slot]')).not.toBeNull()
  expect(document.querySelector('[data-custom-servers-slot="list"]')).not.toBeNull()
})
