/** Parse the private Desktop Host invocation before the HTTP listener binds. */
import type { Context } from '@deepseek-ai/cordis'
import { parseCmdline } from '@deepseek-ai/dsh-cmdline'
import { Command } from 'commander'

/** Stable Cordis plugin name. */
export const name = 'desktop-startup'

/** Resolve invocation arguments before evaluating listener configuration. */
export const inject = ['cmdlineArgs']

/** Publish the loopback endpoint selected by the desktop process.
 * @param ctx Plugin context containing the private invocation.
 */
export function apply(ctx: Context): void {
  const program = new Command()
    .name('misi --profile desktop')
    .option('--host <host>', 'loopback address', '127.0.0.1')
    .option('--port <port>', 'local listener port', '0')
    .option('--no-open')
  program.action(() => {
    const { host, port } = program.opts<{ host: string; port: string }>()
    if (host !== '127.0.0.1') program.error('Desktop requires an IPv4 loopback address')
    if (!/^\d+$/.test(port) || Number(port) > 65535) program.error('Invalid desktop listener port')
    ctx.provide('desktopStartup', { host, port: Number(port), trustedHosts: [] })
  })
  parseCmdline(ctx, program)
}
