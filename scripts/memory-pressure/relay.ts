/** Plain Node relay. Only the supervisor can release the workload after Job assignment. */

import { spawnSync } from 'node:child_process'

function receive(): Promise<unknown> {
  return new Promise(resolve => process.once('message', resolve))
}

if (process.send === undefined) throw new Error('The memory benchmark relay requires supervisor IPC')
if (await receive() !== 'probe') throw new Error('Expected the Job supervisor probe')
process.send('ready')
if (await receive() !== 'start') throw new Error('Expected verified Job assignment')

const started = performance.now()
const result = spawnSync(process.execPath, process.argv.slice(2), {
  encoding: 'utf8', windowsHide: true, stdio: ['ignore', 'pipe', 'inherit'],
})
const wallMs = performance.now() - started
if (result.error !== undefined) throw result.error
if (result.status === null) throw new Error(`Benchmark ended by ${String(result.signal)}`)
process.send({ wallMs, stdout: result.stdout })
process.exitCode = result.status
