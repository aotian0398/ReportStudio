/// Common paper sizes at the CSS reference resolution (96 DPI, 1 px = 1/96 in).
/// A portrait page is `width × height`; landscape swaps the two.
export type PaperOrientation = 'portrait' | 'landscape'

export interface PaperPreset {
  key: string
  name: string
  orientation: PaperOrientation
  width: number
  height: number
}

const SHEETS: { name: string; shortSide: number; longSide: number }[] = [
  { name: 'A4', shortSide: 794, longSide: 1123 },
  { name: 'A3', shortSide: 1123, longSide: 1587 },
  { name: 'A5', shortSide: 559, longSide: 794 },
  { name: 'B5', shortSide: 665, longSide: 945 },
  { name: 'B4', shortSide: 945, longSide: 1334 },
  { name: 'Letter', shortSide: 816, longSide: 1056 },
  { name: 'Legal', shortSide: 816, longSide: 1344 },
]

export const CUSTOM_PAPER_KEY = 'custom'

export const PAPER_PRESETS: PaperPreset[] = SHEETS.flatMap((sheet) => [
  {
    key: `${sheet.name.toLowerCase()}-portrait`,
    name: sheet.name,
    orientation: 'portrait' as const,
    width: sheet.shortSide,
    height: sheet.longSide,
  },
  {
    key: `${sheet.name.toLowerCase()}-landscape`,
    name: sheet.name,
    orientation: 'landscape' as const,
    width: sheet.longSide,
    height: sheet.shortSide,
  },
])

export function findPaperPresetKey(width: number, height: number): string {
  const preset = PAPER_PRESETS.find(
    (item) => Math.abs(item.width - Number(width)) < 0.5 && Math.abs(item.height - Number(height)) < 0.5,
  )
  return preset?.key || CUSTOM_PAPER_KEY
}

export function findPaperPreset(key: string): PaperPreset | undefined {
  return PAPER_PRESETS.find((item) => item.key === key)
}
