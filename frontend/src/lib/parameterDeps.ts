/// Dependency helpers for cascading enum parameters. A parameter's `optionsFilterSql` may
/// reference other parameters through `{{p:name}}`; those parents must be present before the
/// child options can narrow. Names are compared case-insensitively (lower-cased here).
const PARAM_REF = /\{\{\s*p:([^}|]+?)\s*\}\}/g

function keyOf(value: unknown) {
  return String(value ?? '').trim().toLowerCase()
}

export function parameterReferences(text: unknown): string[] {
  if (typeof text !== 'string' || !text.includes('{{')) return []
  const out = new Set<string>()
  PARAM_REF.lastIndex = 0
  let match: RegExpExecArray | null
  while ((match = PARAM_REF.exec(text))) {
    const name = keyOf(match[1])
    if (name) out.add(name)
  }
  return Array.from(out)
}

function parentMap(parameters: any[]): Map<string, string[]> {
  const map = new Map<string, string[]>()
  for (const parameter of parameters || []) {
    const name = keyOf(parameter?.name)
    if (!name) continue
    map.set(name, parameterReferences(parameter?.optionsFilterSql).filter((parent) => parent !== name))
  }
  return map
}

/// All parameters that (directly or transitively) filter their options by `changedName`.
export function dependentParameterNames(parameters: any[], changedName: string): string[] {
  const changed = keyOf(changedName)
  if (!changed) return []
  const parents = parentMap(parameters)
  const result = new Set<string>()
  let grew = true
  while (grew) {
    grew = false
    for (const [child, refs] of parents) {
      if (child === changed || result.has(child)) continue
      if (refs.some((ref) => ref === changed || result.has(ref))) {
        result.add(child)
        grew = true
      }
    }
  }
  return Array.from(result)
}

/// Expands a set of directly referenced parameter names with the parents those parameters
/// themselves need for their options filters (transitive, cycle safe).
export function expandReferencedParameterNames(
  parameters: any[],
  names: Iterable<string>,
): Set<string> {
  const expanded = new Set<string>()
  for (const name of names) {
    const key = keyOf(name)
    if (key) expanded.add(key)
  }
  let grew = true
  while (grew) {
    grew = false
    for (const parameter of parameters || []) {
      const name = keyOf(parameter?.name)
      if (!name || !expanded.has(name)) continue
      for (const parent of parameterReferences(parameter?.optionsFilterSql)) {
        if (!expanded.has(parent)) {
          expanded.add(parent)
          grew = true
        }
      }
    }
  }
  return expanded
}

/// Parents before children so cascade controls read top-down in the preview modal.
export function sortParametersForCascade<T>(parameters: T[]): T[] {
  const list = [...(parameters || [])]
  const parents = parentMap(list)
  const depth = new Map<string, number>()
  const visiting = new Set<string>()
  const getDepth = (name: string): number => {
    if (depth.has(name)) return depth.get(name)!
    if (visiting.has(name)) return 0
    visiting.add(name)
    let value = 0
    for (const parent of parents.get(name) || []) value = Math.max(value, getDepth(parent) + 1)
    visiting.delete(name)
    depth.set(name, value)
    return value
  }
  return list.sort((left: any, right: any) => {
    const byDepth = getDepth(keyOf(left?.name)) - getDepth(keyOf(right?.name))
    if (byDepth !== 0) return byDepth
    return String(left?.name || '').localeCompare(String(right?.name || ''), 'zh-CN')
  })
}
