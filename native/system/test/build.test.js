/** Native build behavior with normal, fallback, and missing Node-API headers. */
import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import {
  copyFileSync, existsSync, mkdirSync, mkdtempSync, readdirSync, readFileSync, rmSync,
  symlinkSync, utimesSync, writeFileSync,
} from 'node:fs';
import { createRequire } from 'node:module';
import { tmpdir } from 'node:os';
import { dirname, join } from 'node:path';
import test from 'node:test';
import { fileURLToPath, pathToFileURL } from 'node:url';

const nativeRoot = fileURLToPath(new URL('..', import.meta.url));
const posix = process.platform === 'linux' || process.platform === 'darwin';
const options = { skip: posix ? false : 'The flock addon requires Linux or macOS', timeout: 60_000 };

function fixture(t) {
  const directory = mkdtempSync(join(tmpdir(), 'dsh-native-build-'));
  t.after(() => { rmSync(directory, { recursive: true, force: true }); });
  const root = join(directory, 'native', 'system');
  const host = process.platform + '-' + process.arch;
  for (const sub of ['scripts', 'packages/entry/src', 'packages/' + host]) mkdirSync(join(root, sub), { recursive: true });
  copyFileSync(join(nativeRoot, 'scripts/build.ts'), join(root, 'scripts/build.ts'));
  copyFileSync(join(nativeRoot, 'packages/entry/src/flock.c'), join(root, 'packages/entry/src/flock.c'));
  copyFileSync(join(nativeRoot, 'packages', host, 'prebuilds.json'), join(root, 'packages', host, 'prebuilds.json'));
  writeFileSync(join(root, 'package.json'), JSON.stringify({ type: 'module' }));
  const require = createRequire(join(nativeRoot, 'package.json'));
  const fallbackHeaders = join(dirname(require.resolve('node-api-headers/package.json')), 'include');
  const tsx = pathToFileURL(require.resolve('tsx')).href;
  const nodePrefix = join(directory, 'node');
  const normalHeaders = join(nodePrefix, 'include', 'node');
  mkdirSync(join(nodePrefix, 'bin'), { recursive: true });
  const preload = join(directory, 'preload.mjs');
  writeFileSync(preload,
    'Object.defineProperty(process, "execPath", { value: process.env.TEST_NODE_EXEC_PATH });\n');

  // The build launches compilers and may load an existing addon with process.execPath.
  // Keep the real executable available through the fake prefix.
  symlinkSync(process.execPath, join(nodePrefix, 'bin', 'node'));

  const report = process.report.getReport();
  const output = process.platform === 'linux'
    ? join(root, 'packages', host, 'bin', report.header.glibcVersionRuntime ? 'glibc' : 'musl', 'system.node')
    : join(root, 'packages', host, 'bin', 'system.node');

  function installFallback() {
    mkdirSync(join(root, 'node_modules', 'node-api-headers'), { recursive: true });
    symlinkSync(fallbackHeaders, join(root, 'node_modules', 'node-api-headers', 'include'));
  }
  function installNormal() {
    mkdirSync(dirname(normalHeaders), { recursive: true });
    symlinkSync(fallbackHeaders, normalHeaders);
  }
  function run(args = ['--host-addon-only'], extraEnv = {}) {
    const env = { ...process.env };
    for (const key of ['CI', 'DSH_NODE_INCLUDE', 'DSH_REQUIRE_NATIVE_FLOCK']) delete env[key];
    Object.assign(env, { TEST_NODE_EXEC_PATH: join(nodePrefix, 'bin', 'node') }, extraEnv);
    const result = spawnSync(process.execPath,
      ['--import', pathToFileURL(preload).href, '--import', tsx, join(root, 'scripts', 'build.ts'), ...args],
      { cwd: root, env, encoding: 'utf8' });
    assert.ifError(result.error);
    return { status: result.status, output: result.stdout + result.stderr };
  }
  return { directory, root, output, fallbackHeaders, normalHeaders, installFallback, installNormal, run };
}

const tolerant = ['--host-addon-only', '--allow-missing-node-headers'];

function assertLoads(output) {
  assert.equal(typeof createRequire(import.meta.url)(output).tryLock, 'function');
}

test('builds with the running Node installation headers', options, (t) => {
  const f = fixture(t);
  f.installNormal();
  const result = f.run();
  assert.equal(result.status, 0, result.output);
  assert.doesNotMatch(result.output, /using Node-API headers|warning:/);
  assertLoads(f.output);
});

test('builds the real addon with installed Node-API headers when Node headers are absent', options, (t) => {
  const f = fixture(t);
  f.installFallback();
  const result = f.run();
  assert.equal(result.status, 0, result.output);
  assert.match(result.output, /using Node-API headers/);
  assertLoads(f.output);
  const invalid = f.run(tolerant, { DSH_NODE_INCLUDE: join(f.directory, 'missing') });
  assert.notEqual(invalid.status, 0);
  assert.match(invalid.output, /DSH_NODE_INCLUDE does not contain node_api.h/);
});

test('missing headers fail strict builds and defer only local test preparation', options, (t) => {
  const f = fixture(t);
  for (const [args, env] of [
    [['--host-addon-only'], {}],
    [[], {}],
    [tolerant, { CI: 'true' }],
    [tolerant, { DSH_REQUIRE_NATIVE_FLOCK: '1' }],
    [['--allow-missing-node-headers'], {}],
  ]) {
    const result = f.run(args, env);
    assert.notEqual(result.status, 0, result.output);
  }
  const skipped = f.run(tolerant);
  assert.equal(skipped.status, 0, skipped.output);
  assert.match(skipped.output, /Skipping flock addon for local tests/);
  assert.match(skipped.output, /flock acquisition will fail/);
  assert.equal(existsSync(f.output), false);
});

test('local tests reuse a current addon and discard stale or invalid addons', options, (t) => {
  const f = fixture(t);
  f.installFallback();
  assert.equal(f.run().status, 0);
  rmSync(join(f.root, 'node_modules'), { recursive: true, force: true });
  const built = readFileSync(f.output);

  const reused = f.run(tolerant);
  assert.equal(reused.status, 0, reused.output);
  assert.match(reused.output, /Reusing existing/);
  assert.deepEqual(readFileSync(f.output), built);
  assert.notEqual(f.run().status, 0);

  utimesSync(f.output, new Date(0), new Date(0));
  const stale = f.run(tolerant);
  assert.equal(stale.status, 0, stale.output);
  assert.match(stale.output, /removed stale or invalid/);
  assert.equal(existsSync(f.output), false);

  writeFileSync(f.output, 'invalid addon');
  const invalid = f.run(tolerant);
  assert.equal(invalid.status, 0, invalid.output);
  assert.equal(existsSync(f.output), false);

});

test('compiler errors remain failures in local test preparation', options, (t) => {
  const f = fixture(t);
  f.installFallback();
  writeFileSync(join(f.root, 'packages/entry/src/flock.c'), '#error intentional compiler failure\n');
  const result = f.run(tolerant);
  assert.notEqual(result.status, 0, result.output);
  assert.match(result.output, /intentional compiler failure/);
  assert.equal(existsSync(f.output), false);
});
