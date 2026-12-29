/** Supervise a fresh WinUI release with the Desktop hardware token and signing interlock. */
import { createHash } from 'node:crypto'
import { createReadStream } from 'node:fs'
import { mkdir, readFile, rename, writeFile } from 'node:fs/promises'
import { join, resolve } from 'node:path'
import { readDesktopPackageSettings } from './scripts/desktop-file-settings.mjs'
import { createPackagingRun, recordPackagingEvent } from './scripts/packaging-run.mjs'
import { createWindowsTokenSigner, scrubWindowsSigningEnvironment } from './scripts/windows-sign.mjs'
import { withWindowsSigningStage } from './scripts/windows-signing-stage.mjs'
import { inspectWindowsRuntimeSignature } from './scripts/windows-runtime-signature.mjs'

const [output, crt, nsis, target] = process.argv.slice(2)
const desktop = resolve(import.meta.dirname, '..')
const staging = join(output, 'staging')
const run = createPackagingRun(join(output, 'signing'), { target: 'winui-x64' })
const record = event => recordPackagingEvent(run.directory, event)
const options = { cwd: desktop, env: scrubWindowsSigningEnvironment(process.env) }
const build = stage => run.run(stage, 'pwsh.exe', [
  '-NoProfile', '-File', join(import.meta.dirname, 'build.ps1'), '-Stage', stage,
  '-OutputDirectory', staging, '-CrtDirectory', crt, '-MakeNsis', nsis, '-Target', target,
], options)

let success = false
let stage = 'configuration'
try {
  await mkdir(staging)
  const env = readDesktopPackageSettings(join(desktop, '.env.windows'), name =>
    /^DSH_DESKTOP_WINDOWS_(CER_FILE|SIGNTOOL|KEY_CONTAINER|TOKEN_PIN)$/u.test(name))
  const identity = {
    certificateFile: env.DSH_DESKTOP_WINDOWS_CER_FILE,
    signTool: env.DSH_DESKTOP_WINDOWS_SIGNTOOL,
    keyContainer: env.DSH_DESKTOP_WINDOWS_KEY_CONTAINER,
    tokenPin: env.DSH_DESKTOP_WINDOWS_TOKEN_PIN,
  }
  if (Object.values(identity).some(value => !value?.trim())) throw new Error('Incomplete signing configuration')
  const signer = createWindowsTokenSigner({ ...identity, runDirectory: run.directory })
  stage = 'preflight'
  await withWindowsSigningStage({ stage, record }, () => run.run('preflight:windows-signing', process.execPath,
    ['--import', 'tsx/esm', join(desktop, 'packaging/scripts/windows-signing-preflight.ts')],
    { ...options, timeoutMs: 60_000, env: {
      ...options.env,
      DSH_DESKTOP_WINDOWS_CER_FILE: identity.certificateFile,
      DSH_DESKTOP_WINDOWS_SIGNTOOL: identity.signTool,
      DSH_DESKTOP_WINDOWS_KEY_CONTAINER: identity.keyContainer,
      DSH_DESKTOP_WINDOWS_TOKEN_PIN: identity.tokenPin,
    } }))

  const sign = async path => withWindowsSigningStage({ stage, record }, async () => {
    await signer({ path, hash: 'sha256', isNest: false })
    const result = await inspectWindowsRuntimeSignature(path)
    if (result.status !== 'Valid' || !result.timestamped || !result.thumbprint) throw new Error('Invalid signature')
    record({ type: 'verified-signature', stage, thumbprint: result.thumbprint })
    return result.thumbprint
  })
  stage = 'publish'
  await build('Publish')
  stage = 'application signature'
  const publisher = await sign(join(staging, 'publish/Misi.Native.App.exe'))
  stage = 'pack'
  await build('Pack')
  stage = 'installer signature'
  const name = 'Misi-Native-x64-Setup.exe'
  const setup = join(staging, name)
  if (await sign(setup) !== publisher) throw new Error('Publisher mismatch')
  stage = 'finalize'
  const hashes = JSON.parse(await readFile(join(staging, 'payload-hashes.json'), 'utf8'))
  const hash = createHash('sha256')
  for await (const chunk of createReadStream(setup)) hash.update(chunk)
  hashes[name] = hash.digest('hex').toUpperCase()
  await writeFile(join(output, 'sha256.json'), JSON.stringify(hashes, null, 2) + '\n', { flag: 'wx' })
  await rename(setup, join(output, name))
  success = true
} catch {
  console.error(`Windows signing stopped at ${stage}. Inspect Desktop signing configuration and ${run.directory}.`)
  process.exitCode = 1
} finally {
  run.finish(success)
}
