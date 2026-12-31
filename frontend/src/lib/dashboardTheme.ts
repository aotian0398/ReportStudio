/// Report-level design tokens (see DashboardTheme in ReportStudio.Core). Every field is optional;
/// an empty field means "not set" and leaves that aspect to the app theme / card settings.
/// Presets only fill the tokens — the server's DashboardThemeApplier writes them onto cards.
export type DashboardThemeTokens = {
  primary?: string
  accent?: string
  positive?: string
  negative?: string
  background?: string
  surface?: string
  text?: string
  muted?: string
  border?: string
  radius?: number | null
  padding?: number | null
  shadow?: boolean | null
  fontFamily?: string
  chartColors?: string[]
}

export type DashboardThemePreset = {
  key: string
  /// Chinese source string; the view translates it with t().
  title: string
  tokens: DashboardThemeTokens
}

export const THEME_PRESETS: DashboardThemePreset[] = [
  {
    key: 'default',
    title: '默认清透',
    tokens: {
      primary: '#0d9488',
      accent: '#f59e0b',
      positive: '#16a34a',
      negative: '#dc2626',
      background: '#eef2f6',
      surface: '#ffffff',
      text: '#111827',
      muted: '#6b7280',
      border: '#e5e7eb',
      radius: 10,
      padding: 16,
      shadow: true,
      fontFamily: '',
      chartColors: ['#0d9488', '#3b82f6', '#f59e0b', '#ef4444', '#8b5cf6', '#10b981', '#ec4899', '#64748b'],
    },
  },
  {
    key: 'business',
    title: '商务蓝',
    tokens: {
      primary: '#2563eb',
      accent: '#f59e0b',
      positive: '#16a34a',
      negative: '#dc2626',
      background: '#f1f5f9',
      surface: '#ffffff',
      text: '#0f172a',
      muted: '#64748b',
      border: '#e2e8f0',
      radius: 10,
      padding: 16,
      shadow: true,
      fontFamily: 'sans',
      chartColors: ['#2563eb', '#38bdf8', '#f59e0b', '#10b981', '#8b5cf6', '#ef4444', '#64748b', '#ec4899'],
    },
  },
  {
    key: 'cockpit',
    title: '深色驾驶舱',
    tokens: {
      primary: '#38bdf8',
      accent: '#fbbf24',
      positive: '#34d399',
      negative: '#f87171',
      background: '#0f172a',
      surface: '#1e293b',
      text: '#e2e8f0',
      muted: '#94a3b8',
      border: '#334155',
      radius: 12,
      padding: 14,
      shadow: true,
      fontFamily: 'sans',
      chartColors: ['#38bdf8', '#818cf8', '#34d399', '#fbbf24', '#f472b6', '#f87171', '#a78bfa', '#94a3b8'],
    },
  },
  {
    key: 'warm',
    title: '暖阳橙',
    tokens: {
      primary: '#ea580c',
      accent: '#0d9488',
      positive: '#16a34a',
      negative: '#dc2626',
      background: '#fff7ed',
      surface: '#ffffff',
      text: '#1c1917',
      muted: '#78716c',
      border: '#fed7aa',
      radius: 14,
      padding: 18,
      shadow: true,
      fontFamily: '',
      chartColors: ['#ea580c', '#f59e0b', '#0d9488', '#3b82f6', '#8b5cf6', '#16a34a', '#ec4899', '#78716c'],
    },
  },
]

/// Colours exposed in the designer's theme panel (label is a Chinese source string for t()).
export const THEME_COLOR_TOKENS: Array<{ key: keyof DashboardThemeTokens; label: string; fallback: string }> = [
  { key: 'primary', label: '主色', fallback: '#0d9488' },
  { key: 'background', label: '画布底色', fallback: '#eef2f6' },
  { key: 'surface', label: '卡片底色', fallback: '#ffffff' },
  { key: 'text', label: '文字颜色', fallback: '#111827' },
  { key: 'border', label: '边框颜色', fallback: '#e5e7eb' },
]

export function emptyThemeTokens(): DashboardThemeTokens {
  return { fontFamily: '', chartColors: [] }
}
