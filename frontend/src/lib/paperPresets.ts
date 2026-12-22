/// Common paper sizes at the CSS reference resolution (96 DPI, 1 px = 1/96 in).
/// A portrait page is `width × height`; landscape swaps the two.
export type PaperOrientation = 'portrait' | 'landscape'
export type LengthUnit = 'px' | 'mm'

export const PX_PER_MM = 96 / 25.4

export interface PaperPreset {
  key: string
  name: string
  orientation: PaperOrientation
  width: number
  height: number
  mmWidth: number
  mmHeight: number
}

const SHEETS: { name: string; shortMm: number; longMm: number }[] = [
  { name: 'A4', shortMm: 210, longMm: 297 },
  { name: 'A3', shortMm: 297, longMm: 420 },
  { name: 'A5', shortMm: 148, longMm: 210 },
  { name: 'B5', shortMm: 176, longMm: 250 },
  { name: 'B4', shortMm: 250, longMm: 353 },
  { name: 'Letter', shortMm: 215.9, longMm: 279.4 },
  { name: 'Legal', shortMm: 215.9, longMm: 355.6 },
]

function mmToPx(mm: number): number {
  return Math.round(mm * PX_PER_MM * 100) / 100
}

export const CUSTOM_PAPER_KEY = 'custom'

export const PAPER_PRESETS: PaperPreset[] = SHEETS.flatMap((sheet) => {
  const portrait = {
    width: mmToPx(sheet.shortMm),
    height: mmToPx(sheet.longMm),
    mmWidth: sheet.shortMm,
    mmHeight: sheet.longMm,
  }
  return [
    {
      key: `${sheet.name.toLowerCase()}-portrait`,
      name: sheet.name,
      orientation: 'portrait' as const,
      ...portrait,
    },
    {
      key: `${sheet.name.toLowerCase()}-landscape`,
      name: sheet.name,
      orientation: 'landscape' as const,
      width: portrait.height,
      height: portrait.width,
      mmWidth: portrait.mmHeight,
      mmHeight: portrait.mmWidth,
    },
  ]
})

export function findPaperPresetKey(width: number, height: number): string {
  const preset = PAPER_PRESETS.find(
    (item) => Math.abs(item.width - Number(width)) < 0.6 && Math.abs(item.height - Number(height)) < 0.6,
  )
  return preset?.key || CUSTOM_PAPER_KEY
}

export function findPaperPreset(key: string): PaperPreset | undefined {
  return PAPER_PRESETS.find((item) => item.key === key)
}

/// Canvas geometry is stored in CSS pixels; convert to/from the selected display unit.
export function displayLength(px: number | null | undefined, unit: LengthUnit): number {
  const value = Number(px) || 0
  const converted = unit === 'mm' ? value / PX_PER_MM : value
  return Math.round(converted * 10) / 10
}

export function parseLength(value: unknown, unit: LengthUnit): number {
  const number = Number(value)
  if (!Number.isFinite(number)) return NaN
  return unit === 'mm' ? number * PX_PER_MM : number
}

export function formatLength(px: number | null | undefined, unit: LengthUnit): string {
  return String(displayLength(px, unit))
}
