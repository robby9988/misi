/** Record only module paths and hashes from the installed Host during the RPC verification. */
import { createHash } from 'node:crypto'
import { appendFileSync, readFileSync } from 'node:fs'
import { registerHooks } from 'node:module'
import { relative } from 'node:path'
import { fileURLToPath } from 'node:url'

const startup = /^dsh\/node_modules\/@deepseek-ai\/(?:dsh-desktop-host|dsh-app-boot|dsh-hmr|dsh-api-workspace-controller|dsh-goal|dsh-subagent|dsh-client-remote-connection|dsh)\/lib\/.+\.js$/
registerHooks({
  load(url, context, nextLoad) {
    const result = nextLoad(url, context)
    if (url.startsWith('file:')) {
      const file = fileURLToPath(url)
      const path = relative(process.env.MISI_VERIFY_ROOT, file).replaceAll('\\', '/')
      if (startup.test(path)) {
        const hash = createHash('sha256').update(readFileSync(file)).digest('hex')
        appendFileSync(process.env.MISI_VERIFY_TRACE, JSON.stringify({ path, hash }) + '\n')
      }
    }
    return result
  },
})
