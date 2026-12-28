/**
 * The Connectors tab: its actions beside the first heading, above the custom MCP servers section or one server's page.
 */
import type { ReactNode } from 'react'
import type { PropsLocale, PropsRenderSlots, PropsRuntime } from '@deepseek-ai/dsh-client-ui-slots/client'
import type {} from '@deepseek-ai/dsh-client-ui-plugin-manager/client'
import { assertNever } from '@deepseek-ai/dsh-util-values'
import type { CustomServersView } from './CustomServersSection.tsx'
import css from './ConnectorsTab.module.css'

/** The tab's own pages as the Plugins page keys them: the form of a new server, and one server's page by its row id. */
const NEW_PAGE = 'new'
const SERVER_PAGE = 'server:'

/** The custom servers view a page key of the Plugins page names; no key is the list. */
function viewOf(page: string | undefined): CustomServersView {
  if (page === undefined) return { kind: 'list' }
  return page.startsWith(SERVER_PAGE) ? { kind: 'server', id: page.slice(SERVER_PAGE.length) } : { kind: 'new' }
}

/** What the Connectors tab passes to each of its actions: the change of the view it shows. */
export interface ConnectorsActionOwnerProps {
  readonly setView: (view: CustomServersView) => void
}

/** Tab props: the Plugins page's own-page callbacks, the tab's actions and custom servers section, and the dictionary. */
export type ConnectorsTabProps = PropsRuntime<'plugins.tab'> & PropsRenderSlots<'connectors.actions' | 'connectors.custom'>
  & PropsLocale<'connectors'>

/**
 * Show the custom MCP servers with the tab's actions at the end of the first heading's row. A server's page is one of
 * the tab's own pages on the Plugins page: while one is open, the tab shows only the custom servers section, under the
 * crumb the Plugins page draws.
 * @param props - the owner's page callbacks, the actions' and the section's slots, and the dictionary.
 * @returns the tab's content.
 */
export function ConnectorsTab(props: ConnectorsTabProps): ReactNode {
  const { t, page, openPage, closePage } = props
  const customView = viewOf(page)
  const setCustomView = (view: CustomServersView): void => {
    switch (view.kind) {
      case 'list': closePage(); return
      case 'new': openPage(NEW_PAGE); return
      case 'server': openPage(`${SERVER_PAGE}${view.id}`); return
      /* v8 ignore next -- closed view union */
      default: assertNever(view)
    }
  }
  const custom = props.renderSlot('connectors.custom', { view: customView, setView: setCustomView })
  // A custom server's page replaces the tab's lists.
  if (customView.kind !== 'list') return <section className={css.section} data-connectors>{custom}</section>
  return (
    <section className={css.section} data-connectors>
      <div className={css.headingRow}>
        <h3 className={css.heading}>{t('custom.title')}</h3>
        <div className={css.actions}>{props.renderSlot('connectors.actions', { setView: setCustomView })}</div>
      </div>
      {custom}
    </section>
  )
}
