import { renameSync, writeFileSync } from 'node:fs'
import { resolve } from 'node:path'

// Windows allows a mapped image to be renamed while its readers finish.
export function publishImage(root, destination, bytes) {
  const staged = resolve(root, 'target', 'image-' + process.pid + '.tmp')
  const previous = staged + '.previous'
  writeFileSync(staged, bytes, { flag: 'wx' })
  try {
    renameSync(staged, destination)
  } catch (error) {
    if (!['EPERM', 'EACCES', 'EBUSY'].includes(error.code)) throw error
    renameSync(destination, previous)
    try {
      renameSync(staged, destination)
    } catch (failure) {
      renameSync(previous, destination)
      throw failure
    }
  }
}

export function imports(image) {
  const pe = image.readUInt32LE(0x3c)
  const optional = pe + 24
  if (image.readUInt32LE(pe) !== 0x4550 || image.readUInt16LE(pe + 4) !== 0x8664 ||
      image.readUInt16LE(optional) !== 0x20b) throw new Error('Expected an x64 PE32+ image')
  const sections = optional + image.readUInt16LE(pe + 20)
  function offset(rva) {
    for (let i = 0; i < image.readUInt16LE(pe + 6); i++) {
      const section = sections + i * 40
      const delta = rva - image.readUInt32LE(section + 12)
      if (delta >= 0 && delta < image.readUInt32LE(section + 16))
        return image.readUInt32LE(section + 20) + delta
    }
    throw new Error('Invalid import RVA')
  }
  const names = []
  for (let entry = offset(image.readUInt32LE(optional + 120)); ; entry += 20) {
    const name = image.readUInt32LE(entry + 12)
    if (!name) break
    const start = offset(name)
    const end = image.indexOf(0, start)
    if (end <= start) throw new Error('Invalid import name')
    names.push(image.toString('ascii', start, end))
  }
  const system = /^(kernel32|ntdll|winhttp|bcryptprimitives|api-ms-win-core-synch-[\w-]+)\.dll$/i
  if (!names.length || names.some(name => !system.test(name)))
    throw new Error('Unexpected PE imports: ' + names.join(', '))
  return names
}
