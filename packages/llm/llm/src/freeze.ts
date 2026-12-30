/**
 * Tracked deep-freeze helpers for immutable LLM messages and requests.
 * Subgraphs already frozen through {@link deepFreezeTracked} are skipped in O(1),
 * avoiding repeated deep traversals across long conversation histories.
 * @module @deepseek-ai/dsh-llm/freeze
 */

const deeplyFrozen = new WeakSet<object>()

/**
 * Report whether an object and every reachable non-AbortSignal descendant were deep-frozen here.
 * @param value - object reference to check.
 * @returns true when the object's entire enumerable graph is known to be frozen.
 */
export function isDeeplyFrozen(value: object): boolean {
  return deeplyFrozen.has(value)
}

/**
 * Deep-freeze an object graph in place while skipping live AbortSignal instances and subgraphs
 * already recorded as deeply frozen.
 * @param value - value to freeze.
 * @returns the same value after every reachable enumerable child is frozen.
 */
export function deepFreezeTracked<T>(value: T): T {
  const visited: object[] = []
  const seen = new WeakSet<object>()
  const pending: unknown[] = [value]
  while (pending.length > 0) {
    const node = pending.pop()
    if (node === null || typeof node !== 'object') continue
    if (node instanceof AbortSignal) continue
    if (deeplyFrozen.has(node) || seen.has(node)) continue
    seen.add(node)
    visited.push(node)
    Object.freeze(node)
    for (const key of Object.keys(node)) {
      pending.push(Reflect.get(node, key))
    }
  }
  for (const node of visited) deeplyFrozen.add(node)
  return value
}
