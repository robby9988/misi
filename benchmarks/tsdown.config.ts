import { defineConfig } from 'tsdown'

const shared = {
  format: 'esm' as const,
  platform: 'node' as const,
  target: 'es2024',
  fixedExtension: false,
  dts: false,
  deps: {
    neverBundle: (id: string): boolean => id.startsWith('@deepseek-ai/'),
    onlyBundle: false as const,
  },
}

/**
 * Compile measured benchmark workers while keeping workspace packages on their built `lib` entries.
 */
export default defineConfig([
  {
    ...shared,
    entry: { 'tool-scheduling.worker': 'tool-scheduling/tool-scheduling.worker.ts' },
    outDir: '.dsh-build/tool-scheduling',
    clean: true,
    tsconfig: 'tsconfig.host.json',
  },
  {
    ...shared,
    entry: { 'fs-read-cache.worker': 'fs-read-cache/fs-read-cache.worker.ts' },
    outDir: '.dsh-build/fs-read-cache',
    clean: true,
    tsconfig: 'tsconfig.host.json',
  },
  {
    ...shared,
    entry: {
      'subprocess-spill.worker': 'subprocess-spill/subprocess-spill.worker.ts',
      'stdout-fixture': 'subprocess-spill/stdout-fixture.ts',
    },
    outDir: '.dsh-build/subprocess-spill',
    clean: true,
    tsconfig: 'tsconfig.host.json',
  },
  {
    ...shared,
    entry: { 'pwsh-readiness.worker': 'pwsh-readiness/pwsh-readiness.worker.ts' },
    outDir: '.dsh-build/pwsh-readiness',
    clean: true,
    tsconfig: 'tsconfig.host.json',
  },
  {
    ...shared,
    entry: {
      'tool-execution.worker': 'tool-execution/tool-execution.worker.ts',
      'stdout-fixture': 'tool-execution/stdout-fixture.ts',
    },
    outDir: '.dsh-build/tool-execution',
    clean: true,
    tsconfig: 'tsconfig.host.json',
  },
  {
    ...shared,
    entry: { 'terminal-io.worker': 'terminal-io/terminal-io.worker.ts' },
    outDir: '.dsh-build/terminal-io',
    clean: true,
    tsconfig: 'tsconfig.host.json',
  },
  {
    ...shared,
    entry: {
      'agent-continuation.worker': 'agent-continuation/agent-continuation.worker.ts',
      'child-catalog.worker': 'agent-continuation/child-catalog.worker.ts',
      'profile-continuation.worker': 'agent-continuation/profile-continuation.worker.ts',
      'profile-adapter': 'agent-continuation/profile-adapter.ts',
    },
    outDir: '.dsh-build/agent-continuation',
    clean: true,
    tsconfig: 'tsconfig.host.json',
  },
  {
    ...shared,
    name: 'mcp-tool-discovery',
    entry: { 'prompt-cost.worker': 'mcp-tool-discovery/prompt-cost.worker.ts' },
    outDir: '.dsh-build/mcp-tool-discovery',
    clean: true,
    tsconfig: 'tsconfig.host.json',
  },
  {
    ...shared,
    entry: { 'session-open.worker': 'session-open/session-open.worker.ts' },
    outDir: '.dsh-build/session-open',
    clean: true,
    tsconfig: 'tsconfig.host.json',
  },
  {
    ...shared,
    entry: {
      'session-corpus.worker': 'session-corpus/session-corpus.worker.ts',
      'projection-list.worker': 'session-corpus/projection-list.worker.ts',
    },
    outDir: '.dsh-build/session-corpus',
    clean: true,
    tsconfig: 'tsconfig.host.json',
  },
])
