// @vitest-environment jsdom
import { afterEach, expect, it, vi } from 'vitest'
import { act, cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react'
import { makeTranslate } from '@deepseek-ai/dsh-client-test-runtime'
import { DesktopShortcutsRow } from '../src/client/DesktopShortcuts.tsx'
import type { DesktopMultimodalSettingsApi, DesktopMultimodalStatus } from '../src/client/desktop-bridge.ts'
import { en } from '../src/client/locales.ts'

const t = makeTranslate(en)

function statusWith(overrides: Partial<DesktopMultimodalStatus> = {}): DesktopMultimodalStatus {
  return {
    preferences: {
      voiceToggleAccelerator: 'Alt+Space',
      snapAccelerator: 'Alt+Shift+A',
      win32PttEnabled: false,
      win32PttKey: 'right_alt',
    },
    voiceShortcut: 'registered',
    snapShortcut: 'registered',
    win32Ptt: 'inactive',
    voiceConsumerActive: false,
    ...overrides,
  }
}

function installBridge(bridge: DesktopMultimodalSettingsApi): void {
  Object.defineProperty(window, 'dshDesktop', { configurable: true, value: { multimodal: bridge } })
}

afterEach(() => {
  cleanup()
  Reflect.deleteProperty(window, 'dshDesktop')
  vi.restoreAllMocks()
})

it('renders nothing without the Desktop multimodal bridge', () => {
  const { container } = render(<DesktopShortcutsRow t={t} />)
  expect(container.innerHTML).toBe('')
})

it('loads status on open and updates voice, snap, and push-to-talk preferences', async () => {
  const initial = statusWith({ snapShortcut: 'conflict', win32Ptt: 'disabled' })
  const updateDesktop = vi.fn(async (patch: Partial<DesktopMultimodalStatus['preferences']>) => {
    const preferences = { ...initial.preferences, ...patch }
    return statusWith({
      preferences,
      voiceShortcut: preferences.voiceToggleAccelerator === '' ? 'disabled' : 'registered',
      snapShortcut: preferences.snapAccelerator === '' ? 'disabled' : 'registered',
      win32Ptt: preferences.win32PttEnabled ? 'inactive' : 'disabled',
    })
  })
  const getStatus = vi.fn(async () => initial)
  installBridge({ getStatus, updatePreferences: updateDesktop })

  render(<DesktopShortcutsRow t={t} />)
  expect(await screen.findByDisplayValue('Alt+Shift+A')).toBeTruthy()
  expect(getStatus).toHaveBeenCalledOnce()
  expect(screen.getByText(en['desktop.status.conflict'])).toBeTruthy()
  expect(screen.getByText(en['desktop.win32PttHint'])).toBeTruthy()

  const voice = screen.getByLabelText(en['desktop.voiceShortcut'])
  fireEvent.change(voice, { target: { value: '  Ctrl+Alt+V  ' } })
  fireEvent.blur(voice)
  await waitFor(() => { expect(updateDesktop).toHaveBeenCalledWith({ voiceToggleAccelerator: 'Ctrl+Alt+V' }) })
  expect(await screen.findByDisplayValue('Ctrl+Alt+V')).toBeTruthy()

  const snap = screen.getByLabelText(en['desktop.snapShortcut'])
  fireEvent.change(snap, { target: { value: '' } })
  fireEvent.blur(snap)
  await waitFor(() => { expect(updateDesktop).toHaveBeenCalledWith({ snapAccelerator: '' }) })
  await waitFor(() => { expect(screen.getAllByText(en['desktop.status.disabled']).length).toBeGreaterThan(0) })

  fireEvent.click(screen.getByRole('switch', { name: en['desktop.win32Ptt'] }))
  await waitFor(() => { expect(updateDesktop).toHaveBeenCalledWith({ win32PttEnabled: true }) })
})

it('refreshes from the write result and reports read and write failures', async () => {
  const initial = statusWith()
  const updateDesktop = vi.fn(async () => statusWith({
    preferences: { ...initial.preferences, win32PttEnabled: true },
    win32Ptt: 'active',
    voiceConsumerActive: true,
  }))
  installBridge({ getStatus: vi.fn(async () => initial), updatePreferences: updateDesktop })
  const view = render(<DesktopShortcutsRow t={t} />)
  await screen.findByDisplayValue('Alt+Space')
  fireEvent.click(screen.getByRole('switch', { name: en['desktop.win32Ptt'] }))
  await waitFor(() => { expect(screen.getByText(en['desktop.ptt.active'])).toBeTruthy() })
  expect(screen.getByRole('switch', { name: en['desktop.win32Ptt'] }).getAttribute('aria-checked')).toBe('true')

  updateDesktop.mockRejectedValueOnce(new Error('ipc down'))
  fireEvent.click(screen.getByRole('switch', { name: en['desktop.win32Ptt'] }))
  expect(await screen.findByText('Failed to update desktop shortcut settings: ipc down')).toBeTruthy()
  view.unmount()

  installBridge({ getStatus: vi.fn(async () => { throw new Error('offline') }), updatePreferences: vi.fn() })
  render(<DesktopShortcutsRow t={t} />)
  expect(await screen.findByText('Failed to load desktop shortcut settings: offline')).toBeTruthy()
})

it('renders every shortcut and push-to-talk status label, hiding Windows-only push-to-talk off Windows', async () => {
  const bridge = { getStatus: vi.fn(async () => statusWith()), updatePreferences: vi.fn() }
  installBridge(bridge)
  const view = render(<DesktopShortcutsRow t={t} />)
  await screen.findByDisplayValue('Alt+Space')

  bridge.getStatus.mockResolvedValueOnce(statusWith({ snapShortcut: 'unsupported', voiceShortcut: 'disabled' }))
  view.unmount()
  installBridge(bridge)
  const second = render(<DesktopShortcutsRow t={t} />)
  expect(await screen.findByText(en['desktop.status.unsupported'])).toBeTruthy()
  expect(screen.getByText(en['desktop.status.disabled'])).toBeTruthy()
  second.unmount()

  const unavailable: DesktopMultimodalStatus = {
    ...statusWith({ win32Ptt: 'unavailable', preferences: { ...statusWith().preferences, win32PttEnabled: false } }),
  }
  installBridge({ getStatus: vi.fn(async () => unavailable), updatePreferences: vi.fn() })
  render(<DesktopShortcutsRow t={t} />)
  await screen.findByDisplayValue('Alt+Space')
  expect(screen.queryByRole('switch', { name: en['desktop.win32Ptt'] })).toBeNull()
  await act(async () => {})
})
