import { join, resolve } from 'node:path'

const root = resolve(import.meta.dirname, '../../.winui-build')
const target = join(root, 'targets/win-x64')

/** Only the target directory is distributed. */
export const paths = {
  root, target,
  dsh: join(target, 'dsh'),
  runtime: join(target, 'runtime'),
  downloads: join(root, 'downloads'),
  packageSet: join(root, 'package-set'),
  pnpmStore: join(root, 'store'),
  dshPnpm: join(root, 'pnpm'),
}
