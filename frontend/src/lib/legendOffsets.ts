/// Parses compact legend border offsets such as `l20,t10,r20,b15` or `l20-t10`.
/// Letters are Left / Top / Right / Bottom; separators may be commas, hyphens, semicolons
/// or whitespace. Edges without a token keep the legacy uniform offset.
export interface LegendOffsets {
  top: number
  right: number
  bottom: number
  left: number
}

export const LEGEND_OFFSET_MAX = 2000
export const LEGEND_OFFSET_DEFAULT = 6

const TOKEN = /([ltrbLTRB])\s*(\d+(?:\.\d+)?)/g

function clampOffset(value: number): number {
  return Math.round(Math.min(LEGEND_OFFSET_MAX, Math.max(0, value)) * 100) / 100
}

export function resolveLegendOffsets(
  spec: string | null | undefined,
  fallback: number | null | undefined = LEGEND_OFFSET_DEFAULT,
): LegendOffsets {
  const baseNumber = Number(fallback)
  const base = Number.isFinite(baseNumber)
    ? clampOffset(baseNumber)
    : LEGEND_OFFSET_DEFAULT
  const result: LegendOffsets = { top: base, right: base, bottom: base, left: base }
  const text = String(spec ?? '')
  TOKEN.lastIndex = 0
  let match: RegExpExecArray | null
  while ((match = TOKEN.exec(text)) !== null) {
    const value = clampOffset(Number(match[2]))
    if (!Number.isFinite(value)) continue
    switch (match[1].toLowerCase()) {
      case 'l': result.left = value; break
      case 't': result.top = value; break
      case 'r': result.right = value; break
      case 'b': result.bottom = value; break
    }
  }
  return result
}

export function normalizeLegendOffsets(spec: string | null | undefined): string | null {
  const text = String(spec ?? '')
  const parsed: Record<string, number> = {}
  TOKEN.lastIndex = 0
  let match: RegExpExecArray | null
  while ((match = TOKEN.exec(text)) !== null) {
    const value = Number(match[2])
    if (!Number.isFinite(value)) continue
    parsed[match[1].toLowerCase()] = clampOffset(value)
  }
  const parts = ['l', 't', 'r', 'b']
    .filter((side) => side in parsed)
    .map((side) => `${side}${parsed[side]}`)
  return parts.length ? parts.join(',') : null
}
