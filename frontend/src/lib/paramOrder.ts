/// Persists and applies the user's preferred order of preview parameter controls.
/// The order is stored locally per browser (one key per view + project), so it does not change
/// the workspace definitions or affect other users.

export function loadParameterOrder(storageKey: string): string[] {
  try {
    const raw = localStorage.getItem(storageKey)
    if (!raw) return []
    const parsed = JSON.parse(raw)
    return Array.isArray(parsed) ? parsed.map((item) => String(item ?? '').trim()).filter(Boolean) : []
  } catch {
    return []
  }
}

export function saveParameterOrder(storageKey: string, names: string[]): void {
  try {
    localStorage.setItem(storageKey, JSON.stringify(names))
  } catch {
    /* storage may be unavailable (private mode / quota) — ordering still works for this session */
  }
}

/// Stable sort by the saved order. Unknown parameters keep their original (cascade) order after
/// the known ones, so adding a new parameter never hides it.
export function applyParameterOrder<T extends { name?: string }>(parameters: T[], order: string[]): T[] {
  if (!order.length) return parameters
  const rank = new Map<string, number>()
  order.forEach((name, index) => {
    const key = name.trim().toLowerCase()
    if (key && !rank.has(key)) rank.set(key, index)
  })
  return parameters
    .map((parameter, index) => ({ parameter, index, rank: rank.get(String(parameter.name || '').trim().toLowerCase()) }))
    .sort((left, right) => {
      if (left.rank === undefined && right.rank === undefined) return left.index - right.index
      if (left.rank === undefined) return 1
      if (right.rank === undefined) return -1
      if (left.rank !== right.rank) return left.rank - right.rank
      return left.index - right.index
    })
    .map((entry) => entry.parameter)
}

/// Moves the item at `from` to index `to` (drop-on-slot semantics), returning a new array.
export function moveParameter<T>(parameters: T[], from: number, to: number): T[] {
  if (from === to || from < 0 || to < 0 || from >= parameters.length || to >= parameters.length) return parameters
  const next = [...parameters]
  const [item] = next.splice(from, 1)
  next.splice(to, 0, item)
  return next
}
