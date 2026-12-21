/// Client-side matching for “choose a folder and upload matching Excel files” on an Excel
/// datasource. The browser directory picker only exposes local files (and their names), so this
/// helper decides which .xlsx / .xlsm files to upload; the datasource stores the rule for reuse.

export const EXCEL_FOLDER_MAX_FILES = 50

export type ExcelFolderRuleError = 'needs-name' | 'needs-rule'

export interface ExcelFolderMatcher {
  regex: RegExp
  /// True when the pattern contains / (or \) and should be matched against relative paths
  matchPath: boolean
}

export interface FolderFileLike {
  name: string
  webkitRelativePath?: string
}

const EXCEL_EXTENSION = /\.(xlsx|xlsm)$/i
const RULE_SEPARATOR = /[,，;；\n]+/
const NAME_TOKEN = /\{name\}/i

function escapeRegex(text: string): string {
  return text.replace(/[.+^${}()|[\]\\]/g, '\\$&')
}

/// Builds case-insensitive filename matchers. A rule without * / ? matches as a substring;
/// otherwise * and ? are wildcards. When the rule is empty, the datasource name is used as a
/// substring rule. Returns an error code when neither a rule nor a usable name is available.
export function buildExcelFolderMatchers(
  filePattern: string | null | undefined,
  dataSourceName: string | null | undefined,
): { matchers: ExcelFolderMatcher[]; error?: ExcelFolderRuleError } {
  const raw = String(filePattern ?? '').trim()
  const name = String(dataSourceName ?? '').trim()
  if (raw && NAME_TOKEN.test(raw) && !name) return { matchers: [], error: 'needs-name' }
  const source = raw || (name ? `*${name}*` : '')
  if (!source) return { matchers: [], error: 'needs-rule' }
  const patterns = source
    .replace(/\{name\}/gi, name)
    .split(RULE_SEPARATOR)
    .map((item) => item.trim())
    .filter(Boolean)
  if (!patterns.length) return { matchers: [], error: 'needs-rule' }
  return {
    matchers: patterns.map((pattern) => {
      const normalized = pattern.replace(/\\/g, '/')
      const matchPath = normalized.includes('/')
      const regex = /[*?]/.test(normalized)
        ? new RegExp(`^${escapeRegex(normalized).replace(/\*/g, '.*').replace(/\?/g, '.')}$`, 'i')
        : new RegExp(escapeRegex(normalized), 'i')
      return { regex, matchPath }
    }),
  }
}

function pathCandidates(file: FolderFileLike): { name: string; paths: string[] } {
  const name = String(file?.name ?? '')
  const relative = String(file?.webkitRelativePath ?? '').replace(/\\/g, '/')
  const paths: string[] = []
  if (relative) {
    paths.push(relative)
    const firstSlash = relative.indexOf('/')
    if (firstSlash >= 0) paths.push(relative.slice(firstSlash + 1))
  }
  return { name, paths }
}

/// Selects matching .xlsx / .xlsm files (ignoring Excel lock files `~$...` and dot files) and
/// sorts them naturally by relative path so upload order is deterministic.
export function matchExcelFolderFiles<T extends FolderFileLike>(
  files: T[],
  filePattern: string | null | undefined,
  dataSourceName: string | null | undefined,
): { matched: T[]; error?: ExcelFolderRuleError } {
  const { matchers, error } = buildExcelFolderMatchers(filePattern, dataSourceName)
  if (error) return { matched: [], error }
  const matched = files
    .filter((file) => {
      const { name, paths } = pathCandidates(file)
      if (!EXCEL_EXTENSION.test(name) || name.startsWith('~$') || name.startsWith('.')) return false
      return matchers.some((matcher) =>
        matcher.matchPath
          ? paths.some((candidate) => matcher.regex.test(candidate))
          : matcher.regex.test(name),
      )
    })
    .sort((left, right) => {
      const a = String(left?.webkitRelativePath || left?.name || '')
      const b = String(right?.webkitRelativePath || right?.name || '')
      return a.localeCompare(b, undefined, { numeric: true, sensitivity: 'base' })
    })
  return { matched }
}
