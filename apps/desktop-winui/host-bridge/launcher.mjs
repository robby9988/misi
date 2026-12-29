/**
 * Private stdio NDJSON bridge between the Windows 11 native WinUI 3 shell and Desktop Host.
 * Receives the 43-char base64url secret over private stdin (never argv/env/disk), forks
 * the workspace or installed Desktop Host with Node IPC, and forwards lifecycle events.
 */
import { fork } from 'node:child_process'
import { existsSync, mkdirSync, readFileSync, renameSync, rmSync, writeFileSync } from 'node:fs'
import { createRequire } from 'node:module'
import { join, resolve } from 'node:path'
import { createInterface } from 'node:readline'

function emit(message) {
  process.stdout.write(`${JSON.stringify(message)}\n`)
}

function ensureProfileDir(profileDir) {
  mkdirSync(profileDir, { recursive: true })
  const manifestPath = join(profileDir, 'package.json')
  const bundles = ['@deepseek-ai/dsh-base', '@deepseek-ai/dsh-desktop-app']
  if (existsSync(manifestPath)) {
    const manifest = JSON.parse(readFileSync(manifestPath, 'utf8'))
    const current = manifest.dsh?.profile?.bundles
    if (Array.isArray(current) && current.length === 2 && current[0] === bundles[0]
      && current[1] === '@deepseek-ai/dsh-web-app') {
      manifest.dsh.profile.bundles = bundles
      const temporary = join(profileDir, 'package.json.' + process.pid + '.tmp')
      try {
        writeFileSync(temporary, JSON.stringify(manifest, null, 2) + '\n', { flag: 'wx' })
        renameSync(temporary, manifestPath)
      } finally {
        rmSync(temporary, { force: true })
      }
    }
  } else {
    writeFileSync(
      manifestPath,
      `${JSON.stringify({
        name: '@deepseek-ai/dsh-desktop-runtime',
        private: true,
        version: '0.0.0',
        dsh: { profile: { bundles } },
      }, null, 2)}\n`,
      'utf8',
    )
  }
  const patchPath = join(profileDir, 'cordis.patch.yml')
  if (!existsSync(patchPath)) {
    writeFileSync(patchPath, '[]\n', 'utf8')
  }
}

let child = null
let stopping = false
let started = false

function shutdownChild() {
  if (stopping) return
  stopping = true
  if (!child) {
    emit({ type: 'shutdown-complete' })
    process.exit(0)
  }
  const forceTimer = setTimeout(() => {
    child.kill()
  }, 5000)
  child.once('exit', (code) => {
    clearTimeout(forceTimer)
    emit({ type: 'shutdown-complete' })
    process.exit(code ?? 1)
  })
  try {
    child.send({ type: 'shutdown' })
  } catch {
    try { child.kill() } catch (_alreadyExited) { /* The Host closed its IPC channel during shutdown. */ }
  }
}

const rl = createInterface({ input: process.stdin, crlfDelay: Infinity })

rl.on('line', (line) => {
  const trimmed = line.trim()
  if (!trimmed) return
  let command
  try {
    command = JSON.parse(trimmed)
  } catch (error) {
    emit({ type: 'fatal', message: `Bridge received invalid JSON: ${String(error)}` })
    return
  }

  if (command.type === 'shutdown') {
    shutdownChild()
    return
  }

  if (command.type === 'start') {
    if (started) {
      emit({ type: 'fatal', message: 'Bridge start already received' })
      return
    }
    started = true
    const secret = command.secret
    if (typeof secret !== 'string' || !/^[A-Za-z0-9_-]{43}$/u.test(secret)) {
      emit({ type: 'fatal', message: 'Invalid desktop secret format' })
      process.exit(1)
    }

    const repoRoot = resolve(command.repoRoot || process.cwd())
    const runtimeDir = resolve(command.runtimeDir || join(repoRoot, 'apps', 'desktop-host'))
    const profileDir = resolve(command.profileDir || join(repoRoot, '.dsh-build', 'winui-profile'))
    const primaryRuntime = typeof command.primaryRuntime === 'string' ? command.primaryRuntime : ''
    const hostDir = primaryRuntime
      ? join(runtimeDir, 'node_modules', '@deepseek-ai', 'dsh-desktop-host')
      : join(repoRoot, 'apps', 'desktop-host')
    const hostEntry = resolve(command.hostEntry || join(hostDir, 'lib', 'index.js'))

    if (!existsSync(hostEntry)) {
      emit({ type: 'fatal', message: `Desktop Host entry not found: ${hostEntry}. Run pnpm run build:artifacts first.` })
      process.exit(1)
    }

    const execArgv = [...process.execArgv]
    if (!execArgv.some(arg => /^--max[-_]old[-_]space[-_]size(?:=|$)/u.test(arg))) {
      try {
        const memory = createRequire(hostEntry)('@deepseek-ai/dsh-memory-profile')
        const tierOverride = memory.parseMemoryTier(process.env.DSH_MEMORY_TIER)
        const { hostHeapMb } = memory.resolveMemoryProfile({ ...memory.readHostMemoryInput(), tierOverride })
        if (!Number.isSafeInteger(hostHeapMb) || hostHeapMb <= 0) throw new Error('Invalid Host heap limit')
        execArgv.push(`--max-old-space-size=${hostHeapMb}`)
      } catch (error) {
        emit({ type: 'fatal', message: `Cannot resolve Desktop Host heap limit: ${String(error)}` })
        process.exit(1)
      }
    }

    ensureProfileDir(profileDir)

    const env = { ...process.env }
    const textures = command.textures
    if (textures) delete env.MISI_WINUI_OFFICE_TRANSPORT
    else env.MISI_WINUI_OFFICE_TRANSPORT = 'pagePreview'
    if (typeof command.compileCacheDir === 'string' && command.compileCacheDir.length > 0) {
      mkdirSync(command.compileCacheDir, { recursive: true })
      env.NODE_COMPILE_CACHE = command.compileCacheDir
    }
    if (typeof command.homeDir === 'string' && command.homeDir.length > 0) {
      mkdirSync(command.homeDir, { recursive: true })
      env.MISI_HOME = command.homeDir
      env.DSH_HOME = command.homeDir
    }
    // Never inherit ambient proxy overrides onto loopback desktop IPC.
    for (const key of ['ALL_PROXY', 'HTTP_PROXY', 'HTTPS_PROXY', 'all_proxy', 'http_proxy', 'https_proxy', 'NODE_USE_ENV_PROXY']) {
      delete env[key]
    }

    const args = [runtimeDir, profileDir, primaryRuntime]
    if (primaryRuntime) {
      args.push(join(primaryRuntime, 'dependencies', 'pnpm', 'bin', 'pnpm.mjs'),
        join(primaryRuntime, 'dependencies', 'node', 'bin'))
    }
    if (textures) args.push('--frame-receiver-path', join(textures.directory, 'frame-forwarding.node'))
    child = fork(hostEntry, args, {
      cwd: profileDir,
      execArgv,
      env,
      stdio: ['ignore', 'ignore', 'pipe', 'ipc'],
    })

    if (textures) emit({ type: 'texture-host', pid: child.pid })
    let stderrTail = ''
    child.stderr?.on('data', (chunk) => {
      stderrTail = (stderrTail + chunk.toString('utf8')).slice(-4000)
    })

    child.on('message', (msg) => {
      if (!msg || typeof msg !== 'object') return
      if (msg.type === 'shared-texture' && Number.isSafeInteger(msg.requestId)) {
        const capabilities = textures
          ? { supported: true, pid: textures.pid, ingress: { endpoint: textures.endpoint },
              hop: { addon: join(textures.directory, 'shared-texture-hop.node') } }
          : { supported: false, pid: process.pid, reason: 'WinUI uses page previews' }
        const value = msg.request?.op === 'capabilities' ? capabilities : textures?.adapter ?? null
        child?.send({ type: 'shared-texture', requestId: msg.requestId, value })
      } else if (msg.type === 'starting') {
        emit({ type: 'starting', runId: msg.runId ?? '' })
        child?.send({ type: 'desktop-auth', secret })
      } else if (msg.type === 'ready') {
        emit({ type: 'ready', url: msg.url })
      } else if (msg.type === 'fatal') {
        emit({ type: 'fatal', message: msg.message ?? 'Host fatal error', diagnostic: msg.diagnostic ?? stderrTail })
      }
    })

    child.on('exit', (code, signal) => {
      if (!stopping) {
        emit({ type: 'exited', code: code ?? -1, signal: signal ?? '', stderr: stderrTail })
        process.exit(code ?? 1)
      }
    })
  }
})

rl.on('close', () => {
  shutdownChild()
})
