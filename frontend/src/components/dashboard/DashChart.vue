<template>
  <div ref="host" class="dash-chart">
    <svg
      v-if="ready && hasData"
      :viewBox="`0 0 ${w} ${h}`"
      preserveAspectRatio="none"
      xmlns="http://www.w3.org/2000/svg"
    >
      <template v-if="isPie">
        <g v-for="slice in slices" :key="slice.key">
          <path :d="slice.path" :fill="slice.color" stroke="#fff" stroke-width="1">
            <title>{{ slice.label }}：{{ slice.valueLabel }}（{{ slice.pct }}）</title>
          </path>
        </g>
        <g v-if="showLegend">
          <g v-for="item in legendItems" :key="'lg-' + item.key">
            <rect :x="item.x" :y="item.y + 3" width="9" height="9" rx="2" :fill="item.color" />
            <text :x="item.x + 14" :y="item.y + 11" class="axis">{{ item.label }}</text>
          </g>
        </g>
      </template>

      <template v-else-if="isPoint">
        <g v-for="(line, i) in pointGrid" :key="'pg' + i">
          <line :x1="plot.left" :y1="line.y" :x2="plot.left + plot.w" :y2="line.y" stroke="#e5e7eb" stroke-width="1" />
          <text :x="plot.left - 6" :y="line.y + 4" class="axis" text-anchor="end">{{ line.label }}</text>
        </g>
        <text
          v-for="(label, i) in pointXLabels"
          :key="'px' + i"
          :x="label.x"
          :y="plot.top + plot.h + 16"
          class="axis"
          text-anchor="middle"
        >{{ label.text }}</text>
        <circle
          v-for="item in pointItems"
          :key="'pt' + item.i"
          :cx="item.x"
          :cy="item.y"
          :r="item.r"
          :fill="color"
          fill-opacity="0.68"
          :stroke="color"
          stroke-width="1"
        >
          <title>{{ item.title }}</title>
        </circle>
      </template>

      <template v-else-if="chartType === 'barh'">
        <line
          v-for="(line, i) in barhGrid"
          :key="'hg' + i"
          :x1="line.x"
          :y1="barhPlot.top"
          :x2="line.x"
          :y2="barhPlot.top + barhPlot.h"
          stroke="#e5e7eb"
          stroke-width="1"
        />
        <g v-for="bar in barhBars" :key="'hb' + bar.i">
          <rect :x="bar.x" :y="bar.y" :width="bar.width" :height="bar.height" rx="3" :fill="color">
            <title>{{ bar.category }}：{{ bar.label }}</title>
          </rect>
          <text :x="bar.x - 6" :y="bar.y + bar.height / 2 + 3.5" class="axis" text-anchor="end">{{ bar.category }}</text>
          <text
            v-if="showValues"
            :x="bar.x + bar.width + 5"
            :y="bar.y + bar.height / 2 + 3.5"
            class="value"
          >{{ bar.label }}</text>
        </g>
      </template>

      <template v-else>
        <g v-for="(line, i) in grid" :key="'g' + i">
          <line :x1="plot.left" :y1="line.y" :x2="plot.left + plot.w" :y2="line.y" stroke="#e5e7eb" stroke-width="1" />
          <text :x="plot.left - 6" :y="line.y + 4" class="axis" text-anchor="end">{{ line.label }}</text>
        </g>

        <template v-if="chartType === 'bar'">
          <rect
            v-for="bar in bars"
            :key="'b' + bar.i"
            :x="bar.x"
            :y="bar.y"
            :width="bar.width"
            :height="bar.height"
            rx="3"
            :fill="color"
          >
            <title>{{ categories[bar.i] }}：{{ labels[bar.i] }}</title>
          </rect>
        </template>

        <template v-else>
          <polygon v-if="chartType === 'area'" :points="areaPoints" :fill="color" fill-opacity="0.18" />
          <polyline
            :points="linePoints"
            fill="none"
            :stroke="color"
            stroke-width="2.4"
            stroke-linejoin="round"
            stroke-linecap="round"
          />
          <circle
            v-for="point in points"
            :key="'p' + point.i"
            :cx="point.x"
            :cy="point.y"
            r="3.2"
            fill="#fff"
            :stroke="color"
            stroke-width="2"
          >
            <title>{{ categories[point.i] }}：{{ labels[point.i] }}</title>
          </circle>
        </template>

        <template v-if="showValues">
          <text
            v-for="label in valueLabels"
            :key="'v' + label.i"
            :x="label.x"
            :y="label.y"
            class="value"
            text-anchor="middle"
          >{{ label.text }}</text>
        </template>

        <text
          v-for="label in xLabels"
          :key="'x' + label.i"
          :x="label.x"
          :y="plot.top + plot.h + 16"
          class="axis"
          text-anchor="middle"
        >{{ label.text }}</text>
      </template>
    </svg>
    <div v-else class="chart-empty">暂无数据</div>
  </div>
</template>

<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref } from 'vue'

const props = defineProps<{
  chartType?: string
  categories?: string[]
  values?: number[]
  labels?: string[]
  points?: { label: string; x: number; y: number; size: number }[]
  xAxis?: string
  yAxis?: string
  sizeAxis?: string
  color?: string
  showLegend?: boolean
  showValues?: boolean
}>()

const palette = ['#0d9488', '#3b82f6', '#f59e0b', '#ef4444', '#8b5cf6', '#10b981', '#ec4899', '#64748b']

const host = ref<HTMLElement | null>(null)
const w = ref(320)
const h = ref(180)
let observer: ResizeObserver | null = null

onMounted(() => {
  if (!host.value) return
  observer = new ResizeObserver((entries) => {
    const box = entries[0]?.contentRect
    if (!box) return
    w.value = Math.max(40, Math.round(box.width))
    h.value = Math.max(30, Math.round(box.height))
  })
  observer.observe(host.value)
})

onBeforeUnmount(() => observer?.disconnect())

const chartType = computed(() => props.chartType || 'bar')
const categories = computed(() => props.categories || [])
const values = computed(() => props.values || [])
const labels = computed(() => props.labels || [])
const color = computed(() => props.color || palette[0])
const showLegend = computed(() => props.showLegend !== false)
const showValues = computed(() => !!props.showValues)
const isPie = computed(() => chartType.value === 'pie' || chartType.value === 'donut')
const isPoint = computed(() => chartType.value === 'scatter' || chartType.value === 'bubble')
const pointsData = computed(() => props.points || [])
const hasData = computed(() => (isPoint.value ? pointsData.value.length > 0 : values.value.length > 0))
const ready = computed(() => w.value >= 40 && h.value >= 30)

const plot = computed(() => ({
  left: 46,
  top: 8,
  w: Math.max(1, w.value - 58),
  h: Math.max(1, h.value - 38),
}))

const maxValue = computed(() => {
  const max = Math.max(0, ...values.value)
  return max > 0 ? max : 1
})

function compact(value: number): string {
  const abs = Math.abs(value)
  if (abs >= 100_000_000) return (value / 100_000_000).toFixed(2).replace(/\.?0+$/, '') + '亿'
  if (abs >= 10_000) return (value / 10_000).toFixed(2).replace(/\.?0+$/, '') + '万'
  return value.toLocaleString('zh-CN', { maximumFractionDigits: 2 })
}

const grid = computed(() =>
  [0, 1, 2, 3, 4].map((i) => ({
    y: plot.value.top + (plot.value.h * i) / 4,
    label: compact((maxValue.value * (4 - i)) / 4),
  }))
)

const bars = computed(() => {
  const n = Math.max(1, values.value.length)
  const slot = plot.value.w / n
  const barWidth = Math.max(2, slot * 0.62)
  return values.value.map((value, i) => {
    const barHeight = (Math.max(value, 0) / maxValue.value) * plot.value.h
    return {
      i,
      x: plot.value.left + slot * i + (slot - barWidth) / 2,
      y: plot.value.top + plot.value.h - barHeight,
      width: barWidth,
      height: Math.max(barHeight, 0),
    }
  })
})

const points = computed(() => {
  const n = Math.max(1, values.value.length)
  return values.value.map((value, i) => ({
    i,
    x: plot.value.left + (n === 1 ? plot.value.w / 2 : (plot.value.w * i) / (n - 1)),
    y: plot.value.top + plot.value.h - (Math.max(value, 0) / maxValue.value) * plot.value.h,
  }))
})

const barhPlot = computed(() => ({
  left: 72,
  top: 8,
  w: Math.max(1, w.value - 72 - 44),
  h: Math.max(1, h.value - 16),
}))

const barhGrid = computed(() => [0, 1, 2, 3, 4].map((i) => ({ x: barhPlot.value.left + (barhPlot.value.w * i) / 4 })))

const barhBars = computed(() => {
  const n = Math.max(1, values.value.length)
  const slot = barhPlot.value.h / n
  const barHeight = Math.max(4, slot * 0.62)
  return values.value.map((value, i) => {
    const barWidth = (Math.max(value, 0) / maxValue.value) * barhPlot.value.w
    return {
      i,
      x: barhPlot.value.left,
      y: barhPlot.value.top + slot * i + (slot - barHeight) / 2,
      width: Math.max(barWidth, 0),
      height: barHeight,
      category: truncate(categories.value[i] ?? '', 10),
      label: labels.value[i] ?? compact(value),
    }
  })
})

const pointBounds = computed(() => {
  const list = pointsData.value
  if (!list.length) return { minX: 0, maxX: 1, minY: 0, maxY: 1, minSize: 0, maxSize: 0 }
  const xs = list.map((p) => p.x)
  const ys = list.map((p) => p.y)
  let minX = Math.min(...xs)
  let maxX = Math.max(...xs)
  let minY = Math.min(0, ...ys)
  let maxY = Math.max(0, ...ys)
  if (maxX - minX < 1e-9) maxX = minX + 1
  if (maxY - minY < 1e-9) maxY = minY + 1
  const sizes = list.map((p) => p.size || 0).filter((s) => s > 0)
  return {
    minX,
    maxX,
    minY,
    maxY,
    minSize: sizes.length ? Math.min(...sizes) : 0,
    maxSize: sizes.length ? Math.max(...sizes) : 0,
  }
})

const pointGrid = computed(() =>
  [0, 1, 2, 3, 4].map((i) => ({
    y: plot.value.top + (plot.value.h * i) / 4,
    label: compact(pointBounds.value.maxY - ((pointBounds.value.maxY - pointBounds.value.minY) * i) / 4),
  }))
)

const pointXLabels = computed(() =>
  [0, 1, 2, 3, 4].map((i) => ({
    x: plot.value.left + (plot.value.w * i) / 4,
    text: compact(pointBounds.value.minX + ((pointBounds.value.maxX - pointBounds.value.minX) * i) / 4),
  }))
)

const pointItems = computed(() => {
  const b = pointBounds.value
  return pointsData.value.map((p, i) => {
    const x = plot.value.left + ((p.x - b.minX) / (b.maxX - b.minX)) * plot.value.w
    const y = plot.value.top + plot.value.h - ((p.y - b.minY) / (b.maxY - b.minY)) * plot.value.h
    let r = 4
    if (chartType.value === 'bubble') {
      const range = Math.max(b.maxSize - b.minSize, 1e-9)
      r = (p.size || 0) <= 0 ? 4 : 5 + 15 * Math.sqrt(((p.size || 0) - b.minSize) / range)
    }
    let title = `${p.label} — ${props.xAxis || 'X'}：${compact(p.x)}，${props.yAxis || 'Y'}：${compact(p.y)}`
    if (chartType.value === 'bubble' && props.sizeAxis) title += `，${props.sizeAxis}：${compact(p.size || 0)}`
    return { i, x, y, r, title }
  })
})

const linePoints = computed(() => points.value.map((p) => `${p.x},${p.y}`).join(' '))
const areaPoints = computed(() => {
  if (!points.value.length) return ''
  const base = plot.value.top + plot.value.h
  return `${points.value[0].x},${base} ${linePoints.value} ${points.value[points.value.length - 1].x},${base}`
})

const xLabels = computed(() => {
  const n = values.value.length
  if (!n) return []
  const step = Math.max(1, Math.ceil(n / 8))
  const result: { i: number; x: number; text: string }[] = []
  for (let i = 0; i < n; i += step) {
    const x = plot.value.left + (n === 1 ? plot.value.w / 2 : (plot.value.w * i) / (n - 1))
    result.push({ i, x, text: truncate(categories.value[i] ?? '', 8) })
  }
  return result
})

function truncate(text: string, max: number) {
  return text.length <= max ? text : text.slice(0, max - 1) + '…'
}

const valueLabels = computed(() => {
  if (!showValues.value) return []
  const n = values.value.length
  const slot = plot.value.w / Math.max(n, 1)
  return values.value.map((value, i) => {
    if (chartType.value === 'bar') {
      const barHeight = (Math.max(value, 0) / maxValue.value) * plot.value.h
      return {
        i,
        x: plot.value.left + slot * i + slot / 2,
        y: plot.value.top + plot.value.h - barHeight - 4,
        text: labels.value[i] ?? String(value),
      }
    }
    const point = points.value[i]
    return { i, x: point.x, y: point.y - 8, text: labels.value[i] ?? String(value) }
  })
})

const slices = computed(() => {
  const items: { key: string; label: string; value: number; valueLabel: string }[] = []
  values.value.forEach((value, i) => {
    if (value > 0) {
      items.push({
        key: 's' + i,
        label: categories.value[i] ?? `项${i + 1}`,
        value,
        valueLabel: labels.value[i] ?? String(value),
      })
    }
  })
  if (!items.length) return []
  if (items.length > 8) {
    const head = items.slice(0, 7)
    const rest = items.slice(7)
    head.push({
      key: 'other',
      label: '其他',
      value: rest.reduce((sum, item) => sum + item.value, 0),
      valueLabel: '',
    })
    items.splice(0, items.length, ...head)
  }

  const total = items.reduce((sum, item) => sum + item.value, 0)
  const legendRight = w.value >= 340
  const legendWidth = legendRight ? Math.min(150, w.value * 0.38) : 0
  const chartWidth = legendRight ? w.value - legendWidth : w.value
  const chartHeight = legendRight ? h.value : h.value - Math.min(56, h.value * 0.24)
  const cx = chartWidth / 2
  const cy = chartHeight / 2
  const radius = Math.max(10, Math.min(chartWidth, chartHeight) / 2 - 6)
  const inner = chartType.value === 'donut' ? radius * 0.56 : 0

  let angle = -Math.PI / 2
  return items.map((item, index) => {
    const sweep = (item.value / total) * Math.PI * 2
    const start = point(cx, cy, radius, angle)
    const end = point(cx, cy, radius, angle + sweep)
    const large = sweep > Math.PI ? 1 : 0
    let path = `M${start.x},${start.y} A${radius},${radius} 0 ${large} 1 ${end.x},${end.y}`
    if (inner > 0) {
      const innerEnd = point(cx, cy, inner, angle + sweep)
      const innerStart = point(cx, cy, inner, angle)
      path += ` L${innerEnd.x},${innerEnd.y} A${inner},${inner} 0 ${large} 0 ${innerStart.x},${innerStart.y}`
    } else {
      path += ` L${cx},${cy}`
    }
    path += 'Z'
    angle += sweep
    return {
      key: item.key,
      path,
      color: palette[index % palette.length],
      label: item.label,
      valueLabel: item.valueLabel || compact(item.value),
      pct: total > 0 ? ((item.value / total) * 100).toFixed(1) + '%' : '0%',
      rawLabel: item.label,
      rawPct: total > 0 ? ((item.value / total) * 100).toFixed(1) + '%' : '0%',
      legendRight,
      legendWidth,
      chartWidth,
      chartHeight,
      index,
      count: items.length,
    }
  })
})

const legendItems = computed(() => {
  const list = slices.value
  if (!list.length) return []
  const legendRight = w.value >= 340
  const chartWidth = legendRight ? w.value - Math.min(150, w.value * 0.38) : w.value
  const chartHeight = legendRight ? h.value : h.value - Math.min(56, h.value * 0.24)
  const rowHeight = legendRight
    ? Math.min(20, (h.value - 8) / Math.max(list.length, 1))
    : 16
  const result: { key: string; x: number; y: number; color: string; label: string }[] = []
  for (let i = 0; i < list.length; i++) {
    if (!legendRight && i >= 3) break
    const slice = list[i]
    const x = legendRight ? chartWidth + 4 : 4 + (i % 3) * (w.value / 3)
    const y = legendRight ? 6 + i * rowHeight : chartHeight + 4 + Math.floor(i / 3) * rowHeight
    result.push({
      key: slice.key,
      x,
      y,
      color: slice.color,
      label: `${truncate(slice.rawLabel, legendRight ? 10 : 8)} ${slice.rawPct}`,
    })
  }
  return result
})

function point(cx: number, cy: number, radius: number, angle: number) {
  return { x: cx + radius * Math.cos(angle), y: cy + radius * Math.sin(angle) }
}
</script>

<style scoped>
.dash-chart {
  width: 100%;
  height: 100%;
  min-height: 20px;
}

.dash-chart svg {
  width: 100%;
  height: 100%;
  display: block;
  overflow: visible;
}

.axis,
.value {
  font-size: 10px;
  font-family: inherit;
}

.axis {
  fill: #94a3b8;
}

.value {
  fill: #475569;
}

.chart-empty {
  height: 100%;
  display: flex;
  align-items: center;
  justify-content: center;
  color: #94a3b8;
  font-size: 13px;
}
</style>
