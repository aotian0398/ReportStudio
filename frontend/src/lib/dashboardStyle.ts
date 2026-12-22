/// Shared appearance rules for dashboard cards and canvases.
/// A mode may be "theme" (light/dark-aware surface or ink), "primary" (follows the
/// current theme colour) or "custom" (the card's saved hex colour).
export type ColorMode = 'theme' | 'primary' | 'custom'

export const COLOR_MODE_OPTIONS: Array<{ title: string; value: ColorMode }> = [
  { title: '跟随主题', value: 'theme' },
  { title: '主题色', value: 'primary' },
  { title: '自定义', value: 'custom' },
]

export const FONT_FAMILY_OPTIONS: Array<{ title: string; value: string }> = [
  { title: '跟随主题', value: '' },
  { title: '黑体', value: 'sans' },
  { title: '宋体', value: 'serif' },
  { title: '楷体', value: 'kai' },
  { title: '等宽', value: 'mono' },
]

export const DEFAULT_CARD_BACKGROUND = '#ffffff'
export const DEFAULT_CANVAS_BACKGROUND = '#eef2f6'
export const DEFAULT_TEXT_COLOR = '#111827'
export const DEFAULT_CARD_BORDER = '#e5e7eb'
export const DARK_CARD_BORDER = '#353a44'
export const DARK_CARD_BACKGROUND = '#1f2228'
export const DARK_CANVAS_BACKGROUND = '#16181d'
export const DARK_TEXT_COLOR = '#e5eaf3'

const LEGACY_TEXT_COLORS = [DEFAULT_TEXT_COLOR, '#0e1626']

function textOf(value: unknown) {
  return String(value ?? '').trim().toLowerCase()
}

function parseMode(value: unknown): ColorMode | null {
  const v = textOf(value)
  return v === 'theme' || v === 'primary' || v === 'custom' ? v : null
}

export function isLegacyCardBackground(value: unknown) {
  const v = textOf(value)
  return !v || v === DEFAULT_CARD_BACKGROUND
}

export function isLegacyCanvasBackground(value: unknown) {
  const v = textOf(value)
  return !v || v === DEFAULT_CANVAS_BACKGROUND
}

export function isLegacyTextColor(value: unknown) {
  const v = textOf(value)
  return !v || LEGACY_TEXT_COLORS.includes(v)
}

export function isLegacyBorder(value: unknown) {
  const v = textOf(value)
  return !v || v === DEFAULT_CARD_BORDER
}

export function cardBackgroundMode(card: any): ColorMode {
  return parseMode(card?.backgroundMode) ?? (isLegacyCardBackground(card?.background) ? 'theme' : 'custom')
}

export function cardTextColorMode(card: any): ColorMode {
  return parseMode(card?.textColorMode) ?? (isLegacyTextColor(card?.color) ? 'theme' : 'custom')
}

export function cardBorderMode(card: any): ColorMode {
  return parseMode(card?.borderMode) ?? (isLegacyBorder(card?.borderColor) ? 'theme' : 'custom')
}

export function cardBorderColorCss(card: any) {
  const mode = cardBorderMode(card)
  if (mode === 'theme') return 'var(--rs-dash-card-border)'
  if (mode === 'primary') return 'var(--rs-primary)'
  const color = textOf(card?.borderColor)
  return color ? String(card.borderColor).trim() : 'var(--rs-dash-card-border)'
}

export function dashboardBackgroundMode(dashboard: any): ColorMode {
  return parseMode(dashboard?.backgroundMode) ?? (isLegacyCanvasBackground(dashboard?.background) ? 'theme' : 'custom')
}

export function hasExplicitBackgroundMode(card: any) {
  return parseMode(card?.backgroundMode) != null
}

export function hasExplicitTextColorMode(card: any) {
  return parseMode(card?.textColorMode) != null
}

/// Cards saved before appearance modes existed and carrying a custom background keep the
/// fixed light content palette so their existing text stays readable in dark mode.
export function usesLegacyFixedContent(card: any) {
  return !hasExplicitBackgroundMode(card)
    && !hasExplicitTextColorMode(card)
    && !isLegacyCardBackground(card?.background)
    && isLegacyTextColor(card?.color)
}

export function cardBackgroundCss(card: any) {
  const mode = cardBackgroundMode(card)
  if (mode === 'theme') return 'var(--rs-dash-card-bg)'
  if (mode === 'primary') return 'var(--rs-dash-card-primary-bg)'
  return textOf(card?.background) ? String(card.background).trim() : 'var(--rs-dash-card-bg)'
}

export function canvasBackgroundCss(dashboard: any) {
  const mode = dashboardBackgroundMode(dashboard)
  if (mode === 'theme') return 'var(--rs-dash-canvas-bg)'
  if (mode === 'primary') return 'var(--rs-dash-canvas-primary-bg)'
  return textOf(dashboard?.background) ? String(dashboard.background).trim() : 'var(--rs-dash-canvas-bg)'
}

export function textColorCss(card: any) {
  const mode = cardTextColorMode(card)
  if (mode === 'theme') return 'var(--rs-ink-900)'
  if (mode === 'primary') return 'var(--rs-primary)'
  return textOf(card?.color) ? String(card.color).trim() : 'var(--rs-ink-900)'
}

export function fontFamilyCss(value: unknown) {
  switch (textOf(value)) {
    case 'sans': return 'var(--rs-font-hei)'
    case 'serif': return 'var(--rs-font-serif)'
    case 'kai': return 'var(--rs-font-kai)'
    case 'mono': return 'var(--rs-font-mono)'
    default: return 'var(--rs-font-sans)'
  }
}
