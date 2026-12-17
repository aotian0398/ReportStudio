/// Finds the project parameters a datasource uses, walking its upstream (parent) datasources
/// through `sourceIds`. Used by the preview modal to show only relevant inputs.
const PARAM_REF = /\{\{\s*p:([^}|]+?)\s*\}\}/g

function scan(value: unknown, out: Set<string>) {
  if (typeof value !== 'string' || !value.includes('{{')) return
  PARAM_REF.lastIndex = 0
  let match: RegExpExecArray | null
  while ((match = PARAM_REF.exec(value))) {
    const name = String(match[1] || '').trim().toLowerCase()
    if (name) out.add(name)
  }
}

function scanDefinition(definition: any, out: Set<string>) {
  if (!definition || typeof definition !== 'object') return
  scan(definition.customSql, out)
  scan(definition.dbSql, out)
  scan(definition.rowFilterSql, out)
  for (const filter of definition.filters || []) scan(filter?.value, out)
  for (const column of definition.computedColumns || []) scan(column?.expression, out)
  for (const rule of definition.rowSecurity || []) scan(rule?.clause, out)
}

/// Returns lower-cased parameter names referenced by the datasource and its parent chain.
export function collectDatasourceParameterRefs(
  definition: any,
  lookup: (id: string) => any,
): Set<string> {
  const out = new Set<string>()
  const seen = new Set<string>()
  const visit = (current: any) => {
    if (!current || typeof current !== 'object') return
    const id = String(current.id || '').trim().toLowerCase()
    if (id) {
      if (seen.has(id)) return
      seen.add(id)
    }
    scanDefinition(current, out)
    for (const parentId of current.sourceIds || []) {
      const key = String(parentId || '').trim()
      if (!key) continue
      const parent = lookup(key)
      if (parent) visit(parent)
    }
  }
  visit(definition)
  return out
}
