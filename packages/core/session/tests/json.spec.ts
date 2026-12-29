import fc from 'fast-check'
import { runInNewContext } from 'node:vm'
import { describe, expect, it, vi } from 'vitest'
import { deepEqualJson, isJsonValue, snapshotJsonValue, type JsonValue } from '@deepseek-ai/dsh-util-values'

function objectWithForgedIntrinsicPrototype(revoked = false): Record<string, unknown> {
  const prototype = Object.create(null) as Record<string, unknown>
  const ForgedObject = function ForgedObject(): void {}
  Object.defineProperty(ForgedObject, 'name', { value: 'Object' })
  ForgedObject.prototype = prototype
  const constructor = revoked ? Proxy.revocable(ForgedObject, {}) : undefined
  if (constructor !== undefined) constructor.revoke()
  Object.defineProperty(prototype, 'constructor', { value: constructor?.proxy ?? ForgedObject })
  return Object.assign(Object.create(prototype) as Record<string, unknown>, { value: 1 })
}

describe('snapshotJsonValue and isJsonValue', () => {
  it('copies lossless scalars and rejects lossy ones in both modes', () => {
    fc.assert(fc.property(fc.double(), (number) => {
      const roundTrip: unknown = JSON.parse(JSON.stringify(number))
      const exact = Object.is(roundTrip, number)
      expect(isJsonValue(number)).toBe(exact)
      expect(snapshotJsonValue(number)).toBe(exact ? number : undefined)
    }), { examples: [[-0], [0], [Number.MIN_VALUE], [Number.MAX_VALUE], [NaN], [Infinity], [-Infinity]] })
    for (const scalar of [null, false, true, 'text']) {
      expect(isJsonValue(scalar)).toBe(true)
      expect(snapshotJsonValue(scalar)).toBe(scalar)
    }
    for (const invalid of [1n, () => {}, Symbol('value'), undefined]) {
      expect(isJsonValue(invalid)).toBe(false)
      expect(snapshotJsonValue(invalid)).toBeUndefined()
    }
  })

  it('recursively detaches dense arrays and plain or null-prototype objects', () => {
    const shared = { value: 1 }
    const nullPrototype = Object.assign(Object.create(null) as Record<string, unknown>, { shared })
    const source = { list: [nullPrototype, shared], alias: shared }

    const snapshot = snapshotJsonValue(source)!
    shared.value = 2

    expect(snapshot).toEqual({ list: [{ shared: { value: 1 } }, { value: 1 }], alias: { value: 1 } })
    expect(snapshot).not.toBe(source)
    expect(snapshot.list).not.toBe(source.list)
    expect(snapshot.alias).not.toBe(shared)
    expect(snapshot.list[0]).not.toBe(nullPrototype)
    expect(Object.getPrototypeOf(snapshot.list[0])).toBe(Object.prototype)
  })

  it('detaches foreign JSON and preserves literal keys with local intrinsic prototypes', () => {
    const parse = runInNewContext('JSON.parse') as (text: string) => { nested: JsonValue[] }
    fc.assert(fc.property(fc.jsonValue(), (value) => {
      const text = JSON.stringify({ nested: [value], ['__proto__']: { safe: true } })
      const foreign = parse(text)
      expect(isJsonValue(foreign)).toBe(true)
      expect(isJsonValue(foreign.nested)).toBe(true)
      const snapshot = snapshotJsonValue(foreign)!
      expect(Object.getPrototypeOf(snapshot)).toBe(Object.prototype)
      expect(Object.getPrototypeOf(snapshot.nested)).toBe(Array.prototype)
      expect(Object.hasOwn(snapshot, '__proto__')).toBe(true)
      expect(deepEqualJson(snapshot, foreign)).toBe(true)
      foreign.nested.length = 0
      expect(deepEqualJson(snapshot, foreign)).toBe(false)
      expect(JSON.stringify(snapshot)).toBe(text)
    }), { examples: [[{ ok: true }], [[1, 2]]] })
  })

  it('rejects extra own data and forged prototypes anywhere inside a JSON value', () => {
    const keys = fc.oneof(fc.string(), fc.string().map(name => Symbol(name)))
    fc.assert(fc.property(keys, fc.jsonValue(), fc.nat(8), (key, value, depth) => {
      const record = Object.defineProperty({}, key, { value })
      const array = Object.defineProperty([value], typeof key === 'symbol' ? key : `field${key}`, { value })
      const forged = objectWithForgedIntrinsicPrototype()
      let invalid: unknown[] = [record, array, forged]
      for (let i = 0; i < depth; i++) invalid = invalid.map(child => ({ nested: [child] }))
      for (const entry of invalid) {
        expect(isJsonValue(entry)).toBe(false)
        expect(snapshotJsonValue(entry)).toBeUndefined()
      }
    }), { examples: [['hidden', 1, 0], [Symbol('extra'), 1, 0]] })
  })

  it('accepts intrinsic containers with WebKit native constructor formatting across realms', () => {
    const foreign = runInNewContext('({ Object, Array, value: { nested: [1] } })') as {
      Object: ObjectConstructor
      Array: ArrayConstructor
      value: { nested: number[] }
    }
    const originalDescriptor = Object.getOwnPropertyDescriptor(Function.prototype, 'toString')!
    const originalToString = originalDescriptor.value as (this: unknown) => string
    const toString = vi.spyOn(Function.prototype, 'toString').mockImplementation(function (this: unknown) {
      if (this === Object || this === foreign.Object) return 'function Object() {\n    [native code]\n}'
      if (this === Array || this === foreign.Array) return 'function Array() {\n    [native code]\n}'
      return originalToString.call(this)
    })
    try {
      fc.assert(fc.property(fc.array(fc.integer()), (items) => {
        const remote = new foreign.Array(...items.map(item => ({ item })))
        for (const value of [{ nested: items }, items, foreign.value, foreign.value.nested, remote]) {
          expect(isJsonValue(value)).toBe(true)
          const snapshot = snapshotJsonValue(value)
          expect(snapshot).toEqual(value)
          expect(snapshot).not.toBe(value)
        }
      }), { numRuns: 16, examples: [[[1]]] })
      const forged = objectWithForgedIntrinsicPrototype()
      expect(isJsonValue(forged)).toBe(false)
      expect(snapshotJsonValue(forged)).toBeUndefined()
    } finally {
      toString.mockRestore()
    }
    expect(Object.getOwnPropertyDescriptor(Function.prototype, 'toString')).toEqual(originalDescriptor)
  })

  it('reads each object value and array slot once while materializing', () => {
    class Exotic {
      readonly accepted = false
    }
    let objectReads = 0
    let arrayReads = 0
    const nested = Object.defineProperty({}, 'value', {
      enumerable: true,
      get: () => {
        objectReads += 1
        return objectReads === 1 ? { accepted: true } : new Exotic()
      },
    })
    const array = new Array<unknown>(1)
    Object.defineProperty(array, 0, {
      enumerable: true,
      get: () => {
        arrayReads += 1
        return arrayReads === 1 ? nested : new Exotic()
      },
    })

    expect(snapshotJsonValue(array)).toEqual([{ value: { accepted: true } }])
    expect(objectReads).toBe(1)
    expect(arrayReads).toBe(1)
  })

  it.each(['snapshot', 'predicate'] as const)('keeps captured keys and lengths with depth-first getter reads in %s mode', (mode) => {
    const reads: string[] = []
    const items: unknown[] = [0, 1]
    Object.defineProperty(items, 0, {
      enumerable: true,
      get: () => {
        reads.push('item')
        items[1] = 7
        items.push('added')
        return { get child() { reads.push('child'); return 3 } }
      },
    })
    const source = {
      get items() {
        reads.push('items')
        Object.defineProperty(source, 'added', {
          enumerable: true,
          get: () => { reads.push('added'); return 9 },
        })
        return items
      },
      get tail() { reads.push('tail'); return 4 },
    }

    const result = mode === 'snapshot' ? snapshotJsonValue(source) : isJsonValue(source)

    expect(result).toEqual(mode === 'snapshot' ? { items: [{ child: 3 }, 7], tail: 4 } : true)
    expect(reads).toEqual(['items', 'item', 'child', 'tail'])
  })

  it.each(['snapshot', 'predicate'] as const)('rejects an array slot deleted by an earlier getter in %s mode', (mode) => {
    const source = [0, 1]
    Object.defineProperty(source, 0, {
      enumerable: true,
      get: () => {
        Reflect.deleteProperty(source, 1)
        return 0
      },
    })

    expect(mode === 'snapshot' ? snapshotJsonValue(source) : isJsonValue(source))
      .toBe(mode === 'snapshot' ? undefined : false)
  })

  it.each(['snapshot', 'predicate'] as const)('uses one captured Proxy index schedule in %s mode', (mode) => {
    for (const secondLength of [2, 1.5, Number.NaN]) {
      let coercions = 0
      const length = {
        valueOf() {
          coercions += 1
          if (coercions > 2) throw new Error('length was coerced again')
          return coercions === 1 ? 2 : secondLength
        },
      }
      const source = new Proxy([1, 2], {
        get(target, key): unknown {
          if (key === 'length') return length
          const value: unknown = Reflect.get(target, key)
          return value
        },
      })
      const expected = Number.isNaN(secondLength) ? [] : secondLength === 2 ? [1, 2] : undefined

      const result = mode === 'snapshot' ? snapshotJsonValue(source) : isJsonValue(source)

      expect(result).toEqual(mode === 'snapshot' ? expected : expected !== undefined)
      expect(coercions).toBe(2)
    }
  })

  it('ignores a slot beyond a fractional Proxy length in both modes', () => {
    fc.assert(fc.property(fc.boolean(), fc.integer(), (throwing, value) => {
      let reads = 0
      const source = new Proxy([value], {
        get(target, key): unknown {
          if (key === 'length') return 1 - Number.EPSILON / 2
          if (key === '0') {
            reads += 1
            if (throwing) throw new Error('array slot must not be read')
          }
          const value: unknown = Reflect.get(target, key)
          return value
        },
      })

      expect(JSON.stringify(source)).toBe('[]')
      expect(snapshotJsonValue(source)).toEqual([])
      expect(isJsonValue(source)).toBe(true)
      expect(reads).toBe(0)
    }), { examples: [[true, 42], [false, 42]] })
  })

  it('detaches every occurrence of a shared child in a wide array', () => {
    const shared = { nested: [{ value: 1 }] }
    const source = Array.from({ length: 4_096 }, () => shared)

    expect(isJsonValue(source)).toBe(true)
    const snapshot = snapshotJsonValue(source)!
    expect(snapshot).toEqual(source)
    shared.nested[0]!.value = 2
    snapshot[0]!.nested[0]!.value = 3

    expect(source.at(-1)?.nested[0]?.value).toBe(2)
    expect(snapshot[0]?.nested[0]?.value).toBe(3)
    expect(snapshot.at(-1)?.nested[0]?.value).toBe(1)
  })

  it('detaches deep arrays and records without consuming the JavaScript call stack', () => {
    fc.assert(fc.property(fc.nat(128), fc.boolean(), (depth, arrays) => {
      let value: JsonValue = 'leaf'
      for (let i = 0; i < depth; i++) value = arrays ? [value] : { child: value }
      expect(isJsonValue(value)).toBe(true)
      let cursor: JsonValue | undefined = snapshotJsonValue(value)
      for (let i = 0; i < depth; i++) {
        if (cursor === null || typeof cursor !== 'object') throw new Error('missing nested container')
        cursor = Array.isArray(cursor) ? cursor[0] : cursor.child
      }
      expect(cursor).toBe('leaf')
    }), { numRuns: 24, examples: [[5_000, true], [10_000, false]] })
  })

  it('rejects exotic containers, sparse or decorated arrays, cycles, and invalid children', () => {
    class ExoticObject {
      readonly value = 1
    }
    class ExoticArray extends Array<number> {}
    const sparse = new Array<number>(1)
    const compensatedSparse = new Array<number>(1)
    Object.defineProperty(compensatedSparse, 'extra', { value: true })
    const decorated = [1]
    Object.defineProperty(decorated, 'extra', { value: true })
    const symbolDecorated = [1]
    Object.defineProperty(symbolDecorated, Symbol('extra'), { value: true })
    const hiddenObject = Object.defineProperty({}, 'hidden', { value: true })
    const symbolObject = { [Symbol('extra')]: true }
    const customPrototype = Object.create(null) as Record<string, unknown>
    const customPrototypeObject = Object.assign(Object.create(customPrototype) as Record<string, unknown>, { value: 1 })
    const forgedIntrinsicObject = objectWithForgedIntrinsicPrototype()
    const revokedIntrinsicObject = objectWithForgedIntrinsicPrototype(true)
    const forgedPrototype: unknown[] = []
    Object.setPrototypeOf(forgedPrototype, null)
    const forgedArray = [1]
    Object.setPrototypeOf(forgedArray, forgedPrototype)
    const cyclic: Record<string, unknown> = {}
    cyclic.self = cyclic
    const foreignExotics = runInNewContext(`(() => {
      class Box { constructor() { this.value = 1 } }
      class List extends Array {}
      return [new Box(), new List(1)]
    })()`) as [object, unknown[]]

    const invalid = [
      new ExoticObject(), new Map([['value', 1]]), new ExoticArray(1), ...foreignExotics,
      sparse, compensatedSparse, decorated, Object.assign([1], { extra: true }), symbolDecorated,
      hiddenObject, symbolObject, customPrototypeObject, forgedIntrinsicObject, revokedIntrinsicObject,
      forgedArray, cyclic, [undefined], { value: undefined },
    ]
    for (const value of invalid) {
      expect(isJsonValue(value)).toBe(false)
      expect(snapshotJsonValue(value)).toBeUndefined()
    }
  })

  it('preserves a literal __proto__ JSON key without changing the snapshot prototype', () => {
    const source = Object.create(null) as Record<string, unknown>
    source.__proto__ = { safe: true }

    const snapshot = snapshotJsonValue(source)!

    expect(Object.getPrototypeOf(snapshot)).toBe(Object.prototype)
    expect(Object.prototype.hasOwnProperty.call(snapshot, '__proto__')).toBe(true)
    expect(snapshot.__proto__).toEqual({ safe: true })
  })

  it('propagates a throwing getter after reading it once', () => {
    const failure = new Error('getter failed')
    let reads = 0
    const source = Object.defineProperty({}, 'value', {
      enumerable: true,
      get: () => {
        reads += 1
        throw failure
      },
    })

    expect(() => snapshotJsonValue(source)).toThrow(failure)
    expect(reads).toBe(1)
  })
})

describe('isJsonValue', () => {
  it('accepts dense arrays and plain objects, including null-prototype records', () => {
    const nullPrototype = Object.assign(Object.create(null) as Record<string, unknown>, { value: true })

    expect(isJsonValue([1, { nested: null }, nullPrototype])).toBe(true)
    expect(isJsonValue({ value: [1, 2] })).toBe(true)
    expect(isJsonValue(nullPrototype)).toBe(true)
  })
})
