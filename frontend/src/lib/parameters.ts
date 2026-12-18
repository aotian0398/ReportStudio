/// Shared rules for enum parameters: the "全部" option is always offered, and when it
/// is the default the query is expected to skip the condition instead of matching a literal.
import { t } from '../i18n'

export const ALL_VALUE = '全部'

/// Display label for enum options: the sentinel value stays “全部” for SQL / API calls.
export function parameterOptionTitle(value: unknown) {
  const text = String(value ?? '')
  return text === ALL_VALUE ? t('全部') : text
}

/// Prepends "全部" and removes duplicate / blank entries.
export function withAllOption(options: Array<string | null | undefined>): string[] {
  const result: string[] = [ALL_VALUE]
  const seen = new Set<string>([ALL_VALUE])
  for (const raw of options || []) {
    const value = String(raw ?? '').trim()
    if (!value || seen.has(value)) continue
    seen.add(value)
    result.push(value)
  }
  return result
}

/// A multi-select that has "全部" selected alongside other values collapses to a single
/// state: picking 全部 clears the others; picking another value while 全部 was active
/// drops 全部.
export function normalizeAllSelection(next: string[], previous: string[]): string[] {
  const hasAll = next.includes(ALL_VALUE)
  if (hasAll && next.length > 1) {
    return previous.includes(ALL_VALUE) ? next.filter((value) => value !== ALL_VALUE) : [ALL_VALUE]
  }
  if (!next.length) return [ALL_VALUE]
  return next
}

/// Enum defaults fall back to "全部" when no explicit value is saved.
export function enumDefaultValue(raw: unknown): string {
  const text = String(raw ?? '').trim()
  return text || ALL_VALUE
}

/// Normalizes a single / multi enum value (plain string or JSON array) for display.
/// Suggested date default expressions; the backend accepts both Chinese and English forms
/// (e.g. 今天 / Today, 前7天 / -7d, 现在+2时 / Now+2h).
const DATE_DEFAULT_KEYS = [
  '现在', '今天', '昨天', '本周', '上周', '本月', '上月',
  '前7天', '后7天', '前2时', '后2时', '前30分钟', '后30分钟',
]

export function dateDefaultSuggestions(): string[] {
  return DATE_DEFAULT_KEYS.map((key) => t(key))
}

/// True when a resolved date parameter carries a time component.
export function dateParamHasTime(value: unknown): boolean {
  return String(value ?? '').includes(':')
}

/// Value for an <input type="date"> / <input type="datetime-local"> control.
export function dateParamInputValue(value: unknown): string {
  const raw = String(value ?? '')
  return dateParamHasTime(raw) ? raw.replace(' ', 'T').slice(0, 16) : raw
}

/// Converts a datetime-local value (yyyy-MM-ddTHH:mm[:ss]) back to the API's date-time text.
export function normalizeDateParamInput(value: unknown): string {
  const raw = String(value ?? '').trim()
  if (!raw.includes('T')) return raw
  let text = raw.replace('T', ' ')
  if (text.length === 16) text += ':00'
  return text.length > 19 ? text.slice(0, 19) : text
}

export function enumSelection(raw: unknown, multiple: boolean): string[] {
  const text = String(raw ?? '').trim()
  if (!text || text === ALL_VALUE) return [ALL_VALUE]
  if (multiple && text.startsWith('[')) {
    try {
      const parsed = JSON.parse(text)
      if (Array.isArray(parsed)) {
        const values = parsed.map((item) => String(item ?? '').trim()).filter(Boolean)
        return values.length ? values : [ALL_VALUE]
      }
    } catch {
      // fall through to a plain single value
    }
  }
  return [text]
}
