/// Pure geometry helpers for the dashboard designer (align / distribute). They mutate the card
/// boxes they are given (the reactive card objects) and return how many cards changed, so the
/// caller just marks the dashboard dirty and the undo history records the change.

export type AlignMode = 'left' | 'hcenter' | 'right' | 'top' | 'vcenter' | 'bottom'
export type DistributeAxis = 'horizontal' | 'vertical'

export type CardBox = { x: number; y: number; w: number; h: number }

function clampBox(box: CardBox, width: number, height: number) {
  const w = Math.max(20, Math.min(box.w, width))
  const h = Math.max(20, Math.min(box.h, height))
  box.w = w
  box.h = h
  box.x = Math.round(Math.max(0, Math.min(box.x, width - w)))
  box.y = Math.round(Math.max(0, Math.min(box.y, height - h)))
}

/// Aligns two or more cards to the selection's bounding box (left / centre / right / top /
/// middle / bottom) and keeps the result inside the canvas.
export function alignCards(cards: CardBox[], mode: AlignMode, canvasWidth: number, canvasHeight: number): number {
  if (cards.length < 2) return 0
  const minX = Math.min(...cards.map((card) => card.x))
  const maxX = Math.max(...cards.map((card) => card.x + card.w))
  const minY = Math.min(...cards.map((card) => card.y))
  const maxY = Math.max(...cards.map((card) => card.y + card.h))

  for (const card of cards) {
    switch (mode) {
      case 'left': card.x = minX; break
      case 'hcenter': card.x = (minX + maxX) / 2 - card.w / 2; break
      case 'right': card.x = maxX - card.w; break
      case 'top': card.y = minY; break
      case 'vcenter': card.y = (minY + maxY) / 2 - card.h / 2; break
      case 'bottom': card.y = maxY - card.h; break
      default: break
    }
  }
  for (const card of cards) clampBox(card, canvasWidth, canvasHeight)
  return cards.length
}

/// Distributes three or more cards so the free space between them is equal. Cards keep their
/// order along the axis; their combined span (first start to last end) is preserved.
export function distributeCards(cards: CardBox[], axis: DistributeAxis, canvasWidth: number, canvasHeight: number): number {
  if (cards.length < 3) return 0
  const horizontal = axis === 'horizontal'
  const sorted = [...cards].sort((a, b) => (horizontal ? a.x - b.x : a.y - b.y))
  const startAt = (card: CardBox) => (horizontal ? card.x : card.y)
  const sizeOf = (card: CardBox) => (horizontal ? card.w : card.h)

  const start = Math.min(...sorted.map(startAt))
  const end = Math.max(...sorted.map((card) => startAt(card) + sizeOf(card)))
  const totalSize = sorted.reduce((sum, card) => sum + sizeOf(card), 0)
  const gap = (end - start - totalSize) / (sorted.length - 1)

  let cursor = start
  for (const card of sorted) {
    if (horizontal) card.x = cursor
    else card.y = cursor
    cursor += sizeOf(card) + gap
  }
  for (const card of sorted) clampBox(card, canvasWidth, canvasHeight)
  return sorted.length
}
