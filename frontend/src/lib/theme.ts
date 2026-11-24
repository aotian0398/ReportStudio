export type ThemeMode = 'light' | 'dark' | 'system'

export type ThemePreset = {
  name: string
  value: string
}

export const DEFAULT_PRIMARY = '#009688'
export const DEFAULT_MODE: ThemeMode = 'light'
export const MODE_STORAGE_KEY = 'rs-ui-mode'
export const PRIMARY_STORAGE_KEY = 'rs-ui-primary'

export const themePresets: ThemePreset[] = [
  { name: '青碧', value: '#009688' },
  { name: '拂晓蓝', value: '#409eff' },
  { name: '极客蓝', value: '#1677ff' },
  { name: '晴空青', value: '#00bcd4' },
  { name: '翡翠绿', value: '#10b981' },
  { name: '薰衣草', value: '#7c4dff' },
  { name: '琥珀橙', value: '#f59e0b' },
  { name: '赤霞红', value: '#f56c6c' },
  { name: '玫红', value: '#eb2f96' },
  { name: '石墨灰', value: '#546e7a' },
]

type Rgb = { r: number; g: number; b: number }

function parseHex(value: string): Rgb | null {
  const text = value.trim().replace(/^#/, '')
  const full = text.length === 3 ? text.split('').map((c) => c + c).join('') : text
  if (!/^[0-9a-fA-F]{6}$/.test(full)) return null
  return {
    r: parseInt(full.slice(0, 2), 16),
    g: parseInt(full.slice(2, 4), 16),
    b: parseInt(full.slice(4, 6), 16),
  }
}

function toHex({ r, g, b }: Rgb): string {
  const part = (n: number) => Math.round(Math.max(0, Math.min(255, n))).toString(16).padStart(2, '0')
  return `#${part(r)}${part(g)}${part(b)}`
}

export function normalizeHex(value: string | null | undefined, fallback = DEFAULT_PRIMARY): string {
  if (!value) return fallback
  return parseHex(value) ? (value.startsWith('#') ? value.toLowerCase() : `#${value.toLowerCase()}`) : fallback
}

export function mixHex(value: string, target: string, weight: number): string {
  const a = parseHex(normalizeHex(value))
  const b = parseHex(normalizeHex(target))
  if (!a || !b) return normalizeHex(value)
  const w = Math.max(0, Math.min(1, weight))
  return toHex({
    r: a.r + (b.r - a.r) * w,
    g: a.g + (b.g - a.g) * w,
    b: a.b + (b.b - a.b) * w,
  })
}

export function rgba(hex: string, alpha: number): string {
  const rgb = parseHex(normalizeHex(hex))
  if (!rgb) return `rgba(0, 150, 136, ${alpha})`
  return `rgba(${rgb.r}, ${rgb.g}, ${rgb.b}, ${alpha})`
}

export function makeTheme(primary: string, dark: boolean) {
  const base = dark
    ? {
        background: '#141414',
        surface: '#1e1e1e',
        'surface-variant': '#272727',
        'on-background': '#e5eaf3',
        'on-surface': '#e5eaf3',
      }
    : {
        background: '#f2f3f5',
        surface: '#ffffff',
        'surface-variant': '#f5f7fa',
        'on-background': '#303133',
        'on-surface': '#303133',
      }

  return {
    dark,
    colors: {
      ...base,
      primary,
      'primary-darken-1': mixHex(primary, '#000000', 0.12),
      'primary-darken-2': mixHex(primary, '#000000', 0.24),
      'primary-lighten-1': mixHex(primary, '#ffffff', 0.16),
      'primary-lighten-2': mixHex(primary, '#ffffff', 0.28),
      secondary: '#909399',
      error: '#f56c6c',
      info: '#909399',
      success: '#67c23a',
      warning: '#e6a23c',
    },
  }
}

export function applyVuetifyTheme(theme: any, primary: string) {
  const normalized = normalizeHex(primary)
  for (const name of ['light', 'dark']) {
    const colors = theme?.themes?.value?.[name]?.colors
    if (!colors) continue
    colors.primary = normalized
    colors['primary-darken-1'] = mixHex(normalized, '#000000', 0.12)
    colors['primary-darken-2'] = mixHex(normalized, '#000000', 0.24)
    colors['primary-lighten-1'] = mixHex(normalized, '#ffffff', 0.16)
    colors['primary-lighten-2'] = mixHex(normalized, '#ffffff', 0.28)
  }
}

export function applyCssTheme(primary: string, dark: boolean) {
  const value = normalizeHex(primary)
  const rgb = parseHex(value)
  const root = document.documentElement
  const hover = dark ? mixHex(value, '#ffffff', 0.12) : mixHex(value, '#000000', 0.1)
  const active = dark ? mixHex(value, '#ffffff', 0.2) : mixHex(value, '#000000', 0.2)

  root.style.setProperty('--rs-primary', value)
  root.style.setProperty('--rs-primary-rgb', rgb ? `${rgb.r}, ${rgb.g}, ${rgb.b}` : '0, 150, 136')
  root.style.setProperty('--rs-primary-hover', hover)
  root.style.setProperty('--rs-primary-active', active)
  root.style.setProperty('--rs-primary-light', rgba(value, dark ? 0.2 : 0.1))
  root.style.setProperty('--rs-primary-lighter', rgba(value, dark ? 0.12 : 0.055))
  root.style.setProperty('--rs-primary-border', rgba(value, dark ? 0.36 : 0.24))
  root.style.setProperty('--rs-primary-deep', mixHex(value, '#000000', dark ? 0.28 : 0.55))
  root.style.setProperty('--rs-primary-deep-2', mixHex(value, '#000000', dark ? 0.16 : 0.42))
  root.style.setProperty(
    '--rs-primary-gradient',
    `linear-gradient(135deg, ${mixHex(value, '#ffffff', 0.14)} 0%, ${value} 52%, ${mixHex(value, '#ffffff', 0.22)} 100%)`,
  )

  root.dataset.theme = dark ? 'dark' : 'light'
  root.style.colorScheme = dark ? 'dark' : 'light'
  document.querySelector('meta[name="theme-color"]')?.setAttribute('content', value)
}

export function loadStoredMode(): ThemeMode {
  try {
    const saved = localStorage.getItem(MODE_STORAGE_KEY)
    return saved === 'dark' || saved === 'system' || saved === 'light' ? saved : DEFAULT_MODE
  } catch {
    return DEFAULT_MODE
  }
}

export function loadStoredPrimary(): string {
  try {
    return normalizeHex(localStorage.getItem(PRIMARY_STORAGE_KEY))
  } catch {
    return DEFAULT_PRIMARY
  }
}

export function systemPrefersDark(): boolean {
  try {
    return window.matchMedia('(prefers-color-scheme: dark)').matches
  } catch {
    return false
  }
}
