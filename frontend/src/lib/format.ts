import { t } from '../i18n'

export function formatDateTime(value?: string | null): string {
  if (!value) return '—'
  const date = new Date(value)
  if (Number.isNaN(date.getTime())) return value
  const pad = (n: number) => String(n).padStart(2, '0')
  return `${date.getFullYear()}-${pad(date.getMonth() + 1)}-${pad(date.getDate())} ${pad(date.getHours())}:${pad(date.getMinutes())}`
}

export function formatBytes(bytes?: number | null): string {
  if (bytes === null || bytes === undefined || Number.isNaN(Number(bytes))) return '—'
  const size = Number(bytes)
  if (size < 1024) return `${size} B`
  if (size < 1024 * 1024) return `${(size / 1024).toFixed(1)} KB`
  return `${(size / 1024 / 1024).toFixed(2)} MB`
}

export function fileExtension(name?: string | null): string {
  if (!name) return ''
  const match = /\.([^.]+)$/.exec(name)
  return match ? match[1].toUpperCase() : ''
}

export function fileNameOnly(path?: string | null): string {
  if (!path) return '—'
  return path.replace(/\\/g, '/').split('/').pop() || path
}

/// Series metrics are displayed as “N 个分类” by the evaluator; localize the count for
/// non-Chinese locales while passing through any other display text unchanged.
export function metricDisplayText(value: unknown, fallbackCount?: number): string {
  const text = String(value ?? '').trim()
  const match = /^(\d+)\s*个分类$/.exec(text)
  if (match) return t('{count} 个分类', { count: Number(match[1]) })
  if (text) return text
  return fallbackCount !== undefined ? t('{count} 个分类', { count: fallbackCount }) : ''
}
