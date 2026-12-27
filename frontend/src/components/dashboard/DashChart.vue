<template>
  <div ref="host" class="dash-chart">
    <svg
      v-if="ready && hasData"
      :viewBox="`0 0 ${w} ${h}`"
      preserveAspectRatio="none"
      xmlns="http://www.w3.org/2000/svg"
    >
      <g v-if="showMultiLegend">
        <g v-for="item in seriesLegendItems" :key="item.key">
          <rect :x="item.x" :y="item.y" width="9" height="9" rx="2" :fill="item.color" />
          <text :x="item.x + 13" :y="item.y + 9" class="axis">{{ item.label }}</text>
        </g>
      </g>

      <template v-if="isPie">
        <g v-for="slice in slices" :key="slice.key">
          <path
            :d="slice.path"
            :fill="slice.color"
            stroke="#fff"
            stroke-width="1"
            style="cursor: pointer"
            @click="pick(slice.index, $event)"
          >
            <title>{{ slice.label }}：{{ slice.valueLabel }}（{{ slice.pct }}）</title>
          </path>
        </g>
        <g v-if="showLegend">
          <g v-for="item in legendItems" :key="'lg-' + item.key">
            <rect :x="item.x" :y="item.y" width="9" height="9" rx="2" :fill="item.color" />
            <text :x="item.x + 13" :y="item.y + 9" class="axis">{{ item.label }}</text>
          </g>
        </g>
      </template>

      <template v-else-if="isPoint">
        <g v-for="(line, i) in pointGrid" :key="'pg' + i">
          <line :x1="plot.left" :y1="line.y" :x2="plot.left + plot.w" :y2="line.y" class="chart-grid-line" stroke-width="1" />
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
        <template v-if="!isMultiSeries">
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
          <line
            v-for="(line, i) in barhGrid"
            :key="'mhg' + i"
            :x1="line.x"
            :y1="barhPlot.top"
            :x2="line.x"
            :y2="barhPlot.top + barhPlot.h"
            stroke="#e5e7eb"
            stroke-width="1"
          />
          <g v-for="bar in multiBarhBars" :key="bar.key">
            <rect :x="bar.x" :y="bar.y" :width="bar.width" :height="bar.height" rx="3" :fill="bar.color">
              <title>{{ bar.category }} · {{ bar.seriesName }}：{{ bar.label }}</title>
            </rect>
            <text
              v-if="bar.showCategory"
              :x="bar.categoryX"
              :y="bar.categoryY"
              class="axis"
              text-anchor="end"
            >{{ bar.category }}</text>
            <text
              v-if="showValues && bar.showLabel"
              :x="bar.x + bar.width + 5"
              :y="bar.y + bar.height / 2 + 3.5"
              class="value"
            >{{ bar.label }}</text>
          </g>
        </template>
      </template>

      <template v-else>
        <g v-for="(line, i) in grid" :key="'g' + i">
          <line :x1="plot.left" :y1="line.y" :x2="plot.left + plot.w" :y2="line.y" stroke="#e5e7eb" stroke-width="1" />
          <text :x="plot.left - 6" :y="line.y + 4" class="axis" text-anchor="end">{{ line.label }}</text>
        </g>

        <template v-if="chartType === 'bar'">
          <template v-if="!isMultiSeries">
            <rect
              v-for="bar in bars"
              :key="'b' + bar.i"
              :x="bar.x"
              :y="bar.y"
              :width="bar.width"
              :height="bar.height"
              rx="3"
              :fill="color"
              style="cursor: pointer"
              @click="pick(bar.i, $event)"
            >
              <title>{{ categories[bar.i] }}：{{ labels[bar.i] }}</title>
            </rect>
          </template>
          <template v-else>
            <g v-for="bar in multiBars" :key="bar.key">
              <rect
                :x="bar.x"
                :y="bar.y"
                :width="bar.width"
                :height="bar.height"
                rx="3"
                :fill="bar.color"
                style="cursor: pointer"
                @click="pick(bar.i, $event)"
              >
                <title>{{ bar.category }} · {{ bar.seriesName }}：{{ bar.label }}</title>
              </rect>
              <text
                v-if="showValues && bar.showLabel"
                :x="bar.x + bar.width / 2"
                :y="bar.y - 4"
                class="value"
                text-anchor="middle"
              >{{ bar.label }}</text>
            </g>
          </template>
        </template>

        <template v-else-if="isWaterfall">
          <line
            v-for="(line, i) in waterfallGrid"
            :key="'wg' + i"
            :x1="plot.left"
            :y1="line.y"
            :x2="plot.left + plot.w"
            :y2="line.y"
            stroke="#e5e7eb"
            stroke-width="1"
          />
          <text
            v-for="(line, i) in waterfallGrid"
            :key="'wt' + i"
            :x="plot.left - 6"
            :y="line.y + 4"
            class="axis"
            text-anchor="end"
          >{{ line.label }}</text>
          <line
            v-for="link in waterfallLinks"
            :key="'wl' + link.i"
            :x1="link.x1"
            :y1="link.y"
            :x2="link.x2"
            :y2="link.y"
            class="chart-link-line"
            stroke-width="1"
            stroke-dasharray="3 3"
          />
          <rect
            v-for="bar in waterfallBars"
            :key="'wb' + bar.i"
            :x="bar.x"
            :y="bar.y"
            :width="bar.w"
            :height="bar.h"
            rx="2"
            :fill="bar.negative ? '#ef4444' : color"
          >
            <title>{{ bar.title }}</title>
          </rect>
        </template>

        <template v-else-if="isFunnel">
          <polygon
            v-for="step in funnelSteps"
            :key="'fn' + step.i"
            :points="step.points"
            :fill="step.color"
            style="cursor: pointer"
            @click="pick(step.i, $event)"
          >
            <title>{{ step.title }}</title>
          </polygon>
          <text
            v-for="step in funnelSteps"
            v-show="step.showText"
            :key="'ft' + step.i"
            :x="plot.left + plot.w / 2"
            :y="step.textY"
            class="value"
            fill="#ffffff"
            text-anchor="middle"
          >{{ step.text }}</text>
        </template>

        <template v-else-if="isGauge">
          <path :d="gaugeTrack" fill="none" class="chart-gauge-track" stroke-width="14" stroke-linecap="round" />
          <path
            v-if="gaugeRatio > 0"
            :d="gaugeArc"
            fill="none"
            :stroke="color"
            stroke-width="14"
            stroke-linecap="round"
          />
          <line
            :x1="gauge.cx"
            :y1="gauge.cy"
            :x2="gauge.needleX"
            :y2="gauge.needleY"
            :stroke="color"
            stroke-width="3"
            stroke-linecap="round"
          />
          <circle :cx="gauge.cx" :cy="gauge.cy" r="5" :fill="color" />
          <text
            :x="gauge.cx"
            :y="gauge.valueY"
            class="value"
            :fill="color"
            text-anchor="middle"
            style="font-size: 18px"
          >{{ gaugeText }}</text>
          <text :x="gauge.cx - gauge.radius" :y="gauge.cy + 18" class="axis" text-anchor="middle">0</text>
          <text :x="gauge.cx + gauge.radius" :y="gauge.cy + 18" class="axis" text-anchor="middle">
            {{ compact(gaugeMax) }}
          </text>
        </template>

        <template v-else-if="isHeatmap">
          <g v-for="cell in heatCellRects" :key="'hc' + cell.key">
            <rect
              :x="cell.x"
              :y="cell.y"
              :width="cell.w"
              :height="cell.h"
              rx="2"
              :fill="color"
              :fill-opacity="cell.opacity"
              style="cursor: pointer"
              @click="pick(cell.x, $event)"
            >
              <title>{{ cell.title }}</title>
            </rect>
            <text
              v-if="cell.showText"
              :x="cell.x + cell.w / 2"
              :y="cell.y + cell.h / 2 + 4"
              class="value"
              :fill="cell.opacity > 0.55 ? '#ffffff' : '#334155'"
              text-anchor="middle"
            >{{ cell.label }}</text>
          </g>
          <text
            v-for="label in heatXLabels"
            :key="'hx' + label.i"
            :x="label.x"
            :y="plot.top + plot.h + 16"
            class="axis"
            text-anchor="middle"
          >{{ label.text }}</text>
          <text
            v-for="label in heatYLabels"
            :key="'hy' + label.i"
            :x="heatLeft - 6"
            :y="label.y"
            class="axis"
            text-anchor="end"
          >{{ label.text }}</text>
        </template>

        <template v-else-if="isTreemap">
          <g v-for="cell in treemapCells" :key="'tm' + cell.i">
            <rect
              :x="cell.x"
              :y="cell.y"
              :width="cell.w"
              :height="cell.h"
              rx="2"
              :fill="cell.color"
            >
              <title>{{ cell.title }}</title>
            </rect>
            <template v-if="cell.w > 46 && cell.h > 24">
              <text :x="cell.x + 5" :y="cell.y + 15" class="value" fill="#ffffff">{{ cell.name }}</text>
              <text
                v-if="cell.h > 38"
                :x="cell.x + 5"
                :y="cell.y + 29"
                class="axis"
                fill="#ffffff"
                opacity="0.85"
              >{{ cell.label }}</text>
            </template>
          </g>
        </template>

        <template v-else>
          <template v-if="!isMultiSeries">
            <template v-if="chartType === 'area'">
              <path v-if="smoothLineFit" :d="smoothAreaPath" :fill="color" fill-opacity="0.18" />
              <polygon v-else :points="areaPoints" :fill="color" fill-opacity="0.18" />
            </template>
            <path
              v-if="smoothLineFit"
              :d="smoothLinePath"
              fill="none"
              :stroke="color"
              stroke-width="2.4"
              stroke-linejoin="round"
              stroke-linecap="round"
            />
            <polyline
              v-else
              :points="linePoints"
              fill="none"
              :stroke="color"
              stroke-width="2.4"
              stroke-linejoin="round"
              stroke-linecap="round"
            />
            <circle
              v-for="point in lineChartPoints"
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
          <template v-else>
            <template v-for="s in multiLineSeries" :key="'mls' + s.i">
              <template v-if="chartType === 'area'">
                <path v-if="smoothLineFit" :d="s.smoothAreaPath" :fill="s.color" fill-opacity="0.12" />
                <polygon v-else :points="s.areaPoints" :fill="s.color" fill-opacity="0.12" />
              </template>
              <path
                v-if="smoothLineFit"
                :d="s.smoothLinePath"
                fill="none"
                :stroke="s.color"
                stroke-width="2.4"
                stroke-linejoin="round"
                stroke-linecap="round"
              />
              <polyline
                v-else
                :points="s.polyline"
                fill="none"
                :stroke="s.color"
                stroke-width="2.4"
                stroke-linejoin="round"
                stroke-linecap="round"
              />
              <template v-for="pt in s.points" :key="'mlp' + s.i + '-' + pt.i">
                <circle
                  :cx="pt.x"
                  :cy="pt.y"
                  r="3.2"
                  fill="#fff"
                  :stroke="s.color"
                  stroke-width="2"
                >
                  <title>{{ pt.title }}</title>
                </circle>
                <text
                  v-if="showValues && pt.label"
                  :x="pt.x"
                  :y="pt.y - 8"
                  class="value"
                  text-anchor="middle"
                >{{ pt.label }}</text>
              </template>
            </template>
          </template>
        </template>

        <template v-if="showValues && !isMultiSeries">
          <text
            v-for="label in valueLabels"
            :key="'v' + label.i"
            :x="label.x"
            :y="label.y"
            class="value"
            text-anchor="middle"
          >{{ label.text }}</text>
        </template>

        <template v-if="showCategoryXAxis">
          <text
            v-for="label in xLabels"
            :key="'x' + label.i"
            :x="label.x"
            :y="plot.top + plot.h + 16"
            class="axis"
            text-anchor="middle"
          >{{ label.text }}</text>
        </template>
      </template>
    </svg>
    <div v-else class="chart-empty">{{ $t('暂无数据') }}</div>
  </div>
</template>

<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref } from 'vue'
import { locale, t } from '../../i18n'
import { resolveLegendOffsets } from '../../lib/legendOffsets'

const props = defineProps<{
  chartType?: string
  categories?: string[]
  values?: number[]
  labels?: string[]
  series?: { name?: string; values?: number[]; valueLabels?: string[] }[]
  points?: { label: string; x: number; y: number; size: number }[]
  rowCategories?: string[]
  heatCells?: { x: number; y: number; value: number; label: string }[]
  xAxis?: string
  yAxis?: string
  sizeAxis?: string
  color?: string
  seriesColors?: string[]
  smoothLine?: boolean
  showLegend?: boolean
  legendPosition?: string
  legendOffset?: number
  legendOffsetSpec?: string
  showValues?: boolean
  xAxisSkip?: number
}>()

/// Emitted when a category is clicked — the dashboard turns it into a cross-filter.
const emit = defineEmits<{ select: [payload: { index: number; label: string; additive: boolean }] }>()

function pick(index: number, event?: MouseEvent) {
  if (index < 0) return; // the aggregated "其他" slice has no single category
  emit('select', {
    index,
    label: String(categories.value[index] ?? ''),
    additive: !!(event?.ctrlKey || event?.metaKey),
  })
}

const basePalette = ['#0d9488', '#3b82f6', '#f59e0b', '#ef4444', '#8b5cf6', '#10b981', '#ec4899', '#64748b']
const palette = computed(() => [
  props.color || basePalette[0], ...basePalette.slice(1),
])

function seriesColorAt(index: number): string {
  const custom = String(props.seriesColors?.[index] || '').trim()
  if (custom) return custom
  return index === 0 ? (props.color || basePalette[0]) : basePalette[index % basePalette.length]
}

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
const color = computed(() => props.color || palette.value[0])
const showLegend = computed(() => props.showLegend !== false)
const showValues = computed(() => !!props.showValues)
const xAxisSkip = computed(() => {
  const value = Math.floor(Number(props.xAxisSkip) || 0)
  return Math.min(999, Math.max(0, value))
})
const showCategoryXAxis = computed(() => ['bar', 'line', 'area', 'waterfall'].includes(chartType.value))
const supportsMultiSeries = computed(() => ['bar', 'barh', 'line', 'area'].includes(chartType.value))
const chartSeries = computed(() => {
  const raw = props.series || []
  if (!raw.length) return [{ name: '', values: values.value, valueLabels: labels.value }]
  return raw.map((item, index) => ({
    name: String(item?.name || (raw.length > 1 ? t('系列{n}', { n: index + 1 }) : '')),
    values: Array.isArray(item?.values) ? item.values : [],
    valueLabels: Array.isArray(item?.valueLabels) ? item.valueLabels : [],
  }))
})
const seriesSets = computed(() =>
  chartSeries.value.map((item, index) => ({
    ...item,
    index,
    displayName: item.name || t('系列{n}', { n: index + 1 }),
    color: seriesColorAt(index),
  })),
)
const isMultiSeries = computed(() => supportsMultiSeries.value && chartSeries.value.length > 1)
const isPie = computed(() => chartType.value === 'pie' || chartType.value === 'donut')
const isWaterfall = computed(() => chartType.value === 'waterfall')
const isFunnel = computed(() => chartType.value === 'funnel')
const isGauge = computed(() => chartType.value === 'gauge')
const isTreemap = computed(() => chartType.value === 'treemap')
const isHeatmap = computed(() => chartType.value === 'heatmap')
const isPoint = computed(() => chartType.value === 'scatter' || chartType.value === 'bubble')
const pointsData = computed(() => props.points || [])
const hasData = computed(() =>
  isPoint.value
    ? pointsData.value.length > 0
    : values.value.length > 0 || chartSeries.value.some((item) => item.values.length > 0),
)
const ready = computed(() => w.value >= 40 && h.value >= 30)

const legendOffsets = computed(() => resolveLegendOffsets(props.legendOffsetSpec, props.legendOffset ?? 6))
const requestedLegendPosition = computed(() => {
  const value = String(props.legendPosition || 'auto').toLowerCase()
  return ['top', 'right', 'bottom', 'left'].includes(value) ? value : 'auto'
})
function effectiveLegendPosition(auto: 'top' | 'right' | 'bottom' | 'left') {
  return requestedLegendPosition.value === 'auto' ? auto : requestedLegendPosition.value
}

type LegendItem = { key: string; x: number; y: number; color: string; label: string }
const showMultiLegend = computed(() => isMultiSeries.value && showLegend.value)
const seriesLegendLayout = computed(() => {
  const empty = { items: [] as LegendItem[], height: 0, width: 0, position: 'top' }
  if (!showMultiLegend.value || w.value < 20) return empty
  const position = effectiveLegendPosition('top')
  const offsets = legendOffsets.value
  const rowHeight = 16
  const gap = 8
  const entries = seriesSets.value.map((item, index) => {
    const label = truncate(item.displayName, 12)
    return {
      index,
      key: 'sl' + index,
      color: item.color,
      label,
      itemWidth: 16 + Math.min(item.displayName.length, 12) * 6.5,
    }
  })
  if (position === 'left' || position === 'right') {
    const width = Math.max(20, ...entries.map((item) => item.itemWidth))
    const x = position === 'left' ? offsets.left : Math.max(offsets.left, w.value - offsets.right - width)
    const availableHeight = Math.max(20, h.value - offsets.top - offsets.bottom)
    const sideRowHeight = Math.min(16, Math.max(8, availableHeight / Math.max(entries.length, 1)))
    const items = entries.map((item, index) => ({
      key: item.key,
      x,
      y: offsets.top + index * sideRowHeight,
      color: item.color,
      label: item.label,
    }))
    return { items, height: entries.length * sideRowHeight, width, position }
  }
  const maxWidth = Math.max(40, w.value - offsets.left - offsets.right)
  let cursorX = offsets.left
  let row = 0
  const placed: { key: string; x: number; row: number; color: string; label: string }[] = []
  for (const item of entries) {
    if (cursorX > offsets.left && cursorX + item.itemWidth - gap > offsets.left + maxWidth) {
      row += 1
      cursorX = offsets.left
    }
    placed.push({ key: item.key, x: cursorX, row, color: item.color, label: item.label })
    cursorX += item.itemWidth + gap
  }
  const rows = entries.length ? row + 1 : 0
  const height = rows * rowHeight
  const baseY = position === 'bottom' ? h.value - offsets.bottom - height : offsets.top
  const items = placed.map((item) => ({
    key: item.key,
    x: item.x,
    y: baseY + item.row * rowHeight,
    color: item.color,
    label: item.label,
  }))
  return { items, height, width: maxWidth, position }
})
const seriesLegendItems = computed(() => seriesLegendLayout.value.items)

const plot = computed(() => {
  let left = 46
  let right = 12
  let top = 8
  let bottom = 38
  const legend = seriesLegendLayout.value
  if (showMultiLegend.value && legend.items.length) {
    const offsets = legendOffsets.value
    if (legend.position === 'top') top = offsets.top + legend.height + 6
    else if (legend.position === 'bottom') bottom = 38 + legend.height + offsets.bottom
    else if (legend.position === 'left') left = 46 + legend.width + offsets.left + 6
    else if (legend.position === 'right') right = 12 + legend.width + offsets.right + 6
  }
  return {
    left,
    top,
    w: Math.max(1, w.value - left - right),
    h: Math.max(1, h.value - top - bottom),
  }
})

const maxValue = computed(() => {
  const list = isMultiSeries.value ? chartSeries.value.flatMap((item) => item.values) : values.value
  const max = Math.max(0, ...list)
  return max > 0 ? max : 1
})

function compact(value: number): string {
  if (locale.value !== 'zh-CN') {
    return new Intl.NumberFormat(locale.value, { notation: 'compact', maximumFractionDigits: 1 }).format(value)
  }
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

const lineChartPoints = computed(() => {
  const n = Math.max(1, values.value.length)
  return values.value.map((value, i) => ({
    i,
    x: plot.value.left + (n === 1 ? plot.value.w / 2 : (plot.value.w * i) / (n - 1)),
    y: plot.value.top + plot.value.h - (Math.max(value, 0) / maxValue.value) * plot.value.h,
  }))
})

const barhPlot = computed(() => {
  let left = 72
  let right = 44
  let top = 8
  let bottom = 8
  const legend = seriesLegendLayout.value
  if (showMultiLegend.value && legend.items.length) {
    const offsets = legendOffsets.value
    if (legend.position === 'top') top = offsets.top + legend.height + 6
    else if (legend.position === 'bottom') bottom = 8 + legend.height + offsets.bottom
    else if (legend.position === 'left') left = 72 + legend.width + offsets.left + 6
    else if (legend.position === 'right') right = 44 + legend.width + offsets.right + 6
  }
  return {
    left,
    top,
    w: Math.max(1, w.value - left - right),
    h: Math.max(1, h.value - top - bottom),
  }
})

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

const multiBars = computed(() => {
  if (!isMultiSeries.value || chartType.value !== 'bar') return []
  const list = seriesSets.value
  const n = Math.max(categories.value.length, ...list.map((item) => item.values.length))
  const slot = plot.value.w / Math.max(n, 1)
  const groupWidth = Math.max(1, slot * 0.8)
  const gap = Math.min(2, slot * 0.04)
  const barWidth = Math.max(1, (groupWidth - gap * (list.length - 1)) / list.length)
  const result: {
    key: string
    i: number
    si: number
    category: string
    seriesName: string
    color: string
    label: string
    showLabel: boolean
    x: number
    y: number
    width: number
    height: number
  }[] = []
  for (let i = 0; i < n; i += 1) {
    const category = categories.value[i] ?? ''
    const groupX = plot.value.left + slot * i + (slot - groupWidth) / 2
    for (let si = 0; si < list.length; si += 1) {
      const item = list[si]
      const value = Math.max(item.values[i] ?? 0, 0)
      const label = item.valueLabels[i] ?? ''
      const height = (value / maxValue.value) * plot.value.h
      result.push({
        key: `mb-${si}-${i}`,
        i,
        si,
        category,
        seriesName: item.displayName,
        color: item.color,
        label,
        showLabel: !!label,
        x: groupX + si * (barWidth + gap),
        y: plot.value.top + plot.value.h - height,
        width: barWidth,
        height: Math.max(height, 0),
      })
    }
  }
  return result
})

const multiBarhBars = computed(() => {
  if (!isMultiSeries.value || chartType.value !== 'barh') return []
  const list = seriesSets.value
  const n = Math.max(categories.value.length, ...list.map((item) => item.values.length))
  const slot = barhPlot.value.h / Math.max(n, 1)
  const groupHeight = Math.max(1, slot * 0.78)
  const gap = Math.min(2, slot * 0.04)
  const barHeight = Math.max(1, (groupHeight - gap * (list.length - 1)) / list.length)
  const result: {
    key: string
    i: number
    si: number
    category: string
    seriesName: string
    color: string
    label: string
    showLabel: boolean
    showCategory: boolean
    x: number
    y: number
    width: number
    height: number
    categoryX: number
    categoryY: number
  }[] = []
  for (let i = 0; i < n; i += 1) {
    const category = categories.value[i] ?? ''
    const rowTop = barhPlot.value.top + slot * i
    const groupTop = rowTop + (slot - groupHeight) / 2
    for (let si = 0; si < list.length; si += 1) {
      const item = list[si]
      const value = Math.max(item.values[i] ?? 0, 0)
      const label = item.valueLabels[i] ?? ''
      result.push({
        key: `mhb-${si}-${i}`,
        i,
        si,
        category,
        seriesName: item.displayName,
        color: item.color,
        label,
        showLabel: !!label,
        showCategory: si === 0,
        x: barhPlot.value.left,
        y: groupTop + si * (barHeight + gap),
        width: Math.max((value / maxValue.value) * barhPlot.value.w, 0),
        height: barHeight,
        categoryX: barhPlot.value.left - 6,
        categoryY: rowTop + slot / 2 + 3.5,
      })
    }
  }
  return result
})

const multiLineSeries = computed(() => {
  if (!isMultiSeries.value || !['line', 'area'].includes(chartType.value)) return []
  const n = Math.max(categories.value.length, ...seriesSets.value.map((item) => item.values.length))
  return seriesSets.value.map((item, si) => {
    const points: { i: number; x: number; y: number; label: string; title: string }[] = []
    for (let i = 0; i < n; i += 1) {
      const value = Math.max(item.values[i] ?? 0, 0)
      const x = plot.value.left + (n === 1 ? plot.value.w / 2 : (plot.value.w * i) / (n - 1))
      const y = plot.value.top + plot.value.h - (value / maxValue.value) * plot.value.h
      const label = item.valueLabels[i] ?? ''
      const category = categories.value[i] ?? ''
      points.push({
        i,
        x,
        y,
        label,
        title: `${category} · ${item.displayName}：${label}`,
      })
    }
    const polyline = points.map((point) => `${point.x},${point.y}`).join(' ')
    const baseline = plot.value.top + plot.value.h
    const smooth = smoothPath(points)
    const smoothAreaPath = points.length
      ? `${smooth} L${points[points.length - 1].x},${baseline} L${points[0].x},${baseline} Z`
      : ''
    const areaPoints = points.length
      ? `${points[0].x},${baseline} ${polyline} ${points[points.length - 1].x},${baseline}`
      : ''
    return {
      i: si,
      color: item.color,
      points,
      polyline,
      areaPoints,
      smoothLinePath: smooth,
      smoothAreaPath,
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
    let title = `${p.label}，${props.xAxis || 'X'}：${compact(p.x)}，${props.yAxis || 'Y'}：${compact(p.y)}`
    if (chartType.value === 'bubble' && props.sizeAxis) title += `，${props.sizeAxis}：${compact(p.size || 0)}`
    return { i, x, y, r, title }
  })
})

const smoothLineFit = computed(() =>
  !!props.smoothLine && (chartType.value === 'line' || chartType.value === 'area'),
)
const linePoints = computed(() => lineChartPoints.value.map((p) => `${p.x},${p.y}`).join(' '))
const areaPoints = computed(() => {
  if (!lineChartPoints.value.length) return ''
  const base = plot.value.top + plot.value.h
  return `${lineChartPoints.value[0].x},${base} ${linePoints.value} ${lineChartPoints.value[lineChartPoints.value.length - 1].x},${base}`
})
const smoothLinePath = computed(() => (smoothLineFit.value ? smoothPath(lineChartPoints.value) : ''))
const smoothAreaPath = computed(() => {
  if (!smoothLineFit.value || chartType.value !== 'area' || !lineChartPoints.value.length) return ''
  const base = plot.value.top + plot.value.h
  return `${smoothPath(lineChartPoints.value)} L${lineChartPoints.value[lineChartPoints.value.length - 1].x},${base} L${lineChartPoints.value[0].x},${base} Z`
})

function smoothPath(points: { x: number; y: number }[]): string {
  if (!points.length) return ''
  if (points.length === 1) return `M${points[0].x},${points[0].y}`
  let d = `M${points[0].x},${points[0].y}`
  for (let i = 0; i < points.length - 1; i += 1) {
    const p0 = points[i - 1] || points[i]
    const p1 = points[i]
    const p2 = points[i + 1]
    const p3 = points[i + 2] || p2
    const c1x = p1.x + (p2.x - p0.x) / 6
    const c1y = p1.y + (p2.y - p0.y) / 6
    const c2x = p2.x - (p3.x - p1.x) / 6
    const c2y = p2.y - (p3.y - p1.y) / 6
    d += ` C${c1x},${c1y} ${c2x},${c2y} ${p2.x},${p2.y}`
  }
  return d
}

const xLabels = computed(() => {
  const n = categories.value.length || values.value.length
  if (!n) return []
  const step = xAxisSkip.value + 1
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
    const point = lineChartPoints.value[i]
    return { i, x: point.x, y: point.y - 8, text: labels.value[i] ?? String(value) }
  })
})

const pieItems = computed(() => {
  const items: { key: string; label: string; value: number; valueLabel: string; sourceIndex: number }[] = []
  values.value.forEach((value, i) => {
    if (value > 0) {
      items.push({
        key: 's' + i,
        label: categories.value[i] ?? t('项{n}', { n: i + 1 }),
        value,
        valueLabel: labels.value[i] ?? String(value),
        sourceIndex: i,
      })
    }
  })
  if (items.length > 8) {
    const head = items.slice(0, 7)
    const rest = items.slice(7)
    head.push({
      key: 'other',
      label: t('其他'),
      value: rest.reduce((sum, item) => sum + item.value, 0),
      valueLabel: '',
      sourceIndex: -1,
    })
    return head
  }
  return items
})

const pieGeometry = computed(() => {
  const items = pieItems.value
  const total = items.reduce((sum, item) => sum + item.value, 0)
  const position = effectiveLegendPosition(w.value >= 340 ? 'right' : 'bottom')
  const offsets = legendOffsets.value
  const legendItems: LegendItem[] = []
  let legendWidth = 0
  let legendHeight = 0
  if (showLegend.value && items.length) {
    const labels = items.map((item, index) => ({
      ...item,
      color: palette.value[index % palette.value.length],
      pct: total > 0 ? ((item.value / total) * 100).toFixed(1) + '%' : '0%',
    }))
    if (position === 'left' || position === 'right') {
      const rowHeight = Math.min(20, Math.max(14, (h.value - offsets.top - offsets.bottom) / Math.max(labels.length, 1)))
      const itemWidths = labels.map((item) => 16 + (truncate(item.label, 10).length + item.pct.length + 1) * 6.5)
      legendWidth = Math.min(Math.max(70, Math.max(...itemWidths)), Math.max(60, w.value * 0.42))
      const x = position === 'left' ? offsets.left : Math.max(offsets.left, w.value - offsets.right - legendWidth)
      labels.forEach((item, index) => {
        legendItems.push({
          key: item.key,
          x,
          y: offsets.top + index * rowHeight,
          color: item.color,
          label: `${truncate(item.label, 10)} ${item.pct}`,
        })
      })
      legendHeight = labels.length * rowHeight
    } else {
      const rowHeight = 16
      const maxWidth = Math.max(40, w.value - offsets.left - offsets.right)
      let cursorX = offsets.left
      let row = 0
      const placed: { key: string; x: number; row: number; color: string; label: string }[] = []
      for (const item of labels) {
        const label = `${truncate(item.label, 8)} ${item.pct}`
        const itemWidth = 16 + label.length * 6.5
        if (cursorX > offsets.left && cursorX + itemWidth > offsets.left + maxWidth) {
          row += 1
          cursorX = offsets.left
        }
        placed.push({ key: item.key, x: cursorX, row, color: item.color, label })
        cursorX += itemWidth + 8
      }
      legendHeight = (placed.length ? row + 1 : 0) * rowHeight
      const baseY = position === 'bottom' ? h.value - offsets.bottom - legendHeight : offsets.top
      for (const item of placed) {
        legendItems.push({
          key: item.key,
          x: item.x,
          y: baseY + item.row * rowHeight,
          color: item.color,
          label: item.label,
        })
      }
    }
  }
  const marginLeft = position === 'left' && legendItems.length ? offsets.left + legendWidth + 8 : 6
  const marginRight = position === 'right' && legendItems.length ? offsets.right + legendWidth + 8 : 6
  const marginTop = position === 'top' && legendItems.length ? offsets.top + legendHeight + 8 : 6
  const marginBottom = position === 'bottom' && legendItems.length ? offsets.bottom + legendHeight + 8 : 6
  const chartWidth = Math.max(1, w.value - marginLeft - marginRight)
  const chartHeight = Math.max(1, h.value - marginTop - marginBottom)
  const cx = marginLeft + chartWidth / 2
  const cy = marginTop + chartHeight / 2
  const radius = Math.max(10, Math.min(chartWidth, chartHeight) / 2 - 6)
  const inner = chartType.value === 'donut' ? radius * 0.56 : 0
  return { total, legendItems, cx, cy, radius, inner }
})

const slices = computed(() => {
  const items = pieItems.value
  if (!items.length) return []
  const { total, cx, cy, radius, inner } = pieGeometry.value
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
      color: palette.value[index % palette.value.length],
      label: item.label,
      valueLabel: item.valueLabel || compact(item.value),
      pct: total > 0 ? ((item.value / total) * 100).toFixed(1) + '%' : '0%',
      rawLabel: item.label,
      rawPct: total > 0 ? ((item.value / total) * 100).toFixed(1) + '%' : '0%',
      index: item.sourceIndex,
      count: items.length,
    }
  })
})

const legendItems = computed(() => pieGeometry.value.legendItems)

function point(cx: number, cy: number, radius: number, angle: number) {
  return { x: cx + radius * Math.cos(angle), y: cy + radius * Math.sin(angle) }
}

// ---------------------------------------------------------------- waterfall / funnel / gauge / treemap

const waterfallTotals = computed(() => {
  const totals: number[] = [0]
  for (const value of values.value) totals.push(totals[totals.length - 1] + value)
  return totals
})

const waterfallRange = computed(() => {
  const totals = waterfallTotals.value
  const max = Math.max(0, ...totals)
  const min = Math.min(0, ...totals)
  return { min, span: max - min > 0 ? max - min : 1 }
})

const waterfallY = (value: number) => {
  const { min, span } = waterfallRange.value
  return plot.value.top + plot.value.h - ((value - min) / span) * plot.value.h
}

const waterfallGrid = computed(() =>
  [0, 1, 2, 3, 4].map((i) => {
    const { min, span } = waterfallRange.value
    const value = min + (span * (4 - i)) / 4
    return { y: plot.value.top + (plot.value.h * i) / 4, label: compact(value) }
  }),
)

const waterfallBars = computed(() => {
  const n = Math.max(1, values.value.length)
  const slot = plot.value.w / n
  const barWidth = Math.max(2, slot * 0.58)
  const totals = waterfallTotals.value
  return values.value.map((value, i) => {
    const from = totals[i]
    const to = totals[i + 1]
    const top = Math.min(waterfallY(from), waterfallY(to))
    const height = Math.max(1, Math.abs(waterfallY(from) - waterfallY(to)))
    return {
      i,
      x: plot.value.left + slot * i + (slot - barWidth) / 2,
      y: top,
      w: barWidth,
      h: height,
      negative: value < 0,
      title: `${categories.value[i] ?? ''}：${value >= 0 ? '+' : ''}${labels.value[i] ?? value} → ${compact(to)}`,
    }
  })
})

const waterfallLinks = computed(() => {
  const n = Math.max(1, values.value.length)
  const slot = plot.value.w / n
  const barWidth = Math.max(2, slot * 0.58)
  const totals = waterfallTotals.value
  return values.value.map((_, i) => {
    if (i === 0) return null
    const x = plot.value.left + slot * i + (slot - barWidth) / 2
    return {
      i,
      x1: x - (slot - barWidth) / 2,
      x2: x,
      y: waterfallY(totals[i]),
    }
  }).filter(Boolean) as { i: number; x1: number; x2: number; y: number }[]
})

const funnelSteps = computed(() => {
  const list = values.value
  const max = Math.max(1, ...list)
  const total = list.reduce((sum, value) => sum + Math.max(value, 0), 0)
  const n = Math.max(1, list.length)
  const rowHeight = plot.value.h / n
  const cx = plot.value.left + plot.value.w / 2
  return list.map((value, i) => {
    const topWidth = Math.max(6, (Math.max(value, 0) / max) * plot.value.w)
    const next = i + 1 < n ? list[i + 1] : value * 0.92
    const bottomWidth = Math.max(6, (Math.max(next, 0) / max) * plot.value.w)
    const y1 = plot.value.top + rowHeight * i
    const y2 = y1 + rowHeight - 2
    const pct = total > 0 ? ((Math.max(value, 0) / total) * 100).toFixed(1) + '%' : '0%'
    const name = categories.value[i] ?? ''
    const label = labels.value[i] ?? String(value)
    return {
      i,
      points: [
        [cx - topWidth / 2, y1],
        [cx + topWidth / 2, y1],
        [cx + bottomWidth / 2, y2],
        [cx - bottomWidth / 2, y2],
      ].map(([x, y]) => `${x.toFixed(2)},${y.toFixed(2)}`).join(' '),
      color: palette.value[i % palette.value.length],
      title: `${name}：${label} · ${pct}`,
      showText: rowHeight >= 18,
      textY: y1 + rowHeight / 2 + 4,
      text: `${name.slice(0, 10)} ${label}`,
    }
  })
})

function niceCeil(value: number): number {
  if (value <= 0) return 1
  const magnitude = Math.pow(10, Math.floor(Math.log10(value)))
  const normalized = value / magnitude
  const step = normalized <= 1 ? 1 : normalized <= 2 ? 2 : normalized <= 5 ? 5 : 10
  return step * magnitude
}

const gaugeMax = computed(() => niceCeil(Math.max(1, ...values.value, values.value[0] ?? 0)))

const gaugeRatio = computed(() => Math.min(1, Math.max(0, (values.value[0] ?? 0) / gaugeMax.value)))

const gaugeText = computed(() => labels.value[0] ?? compact(values.value[0] ?? 0))

const gauge = computed(() => {
  const cx = w.value / 2
  const cy = h.value * 0.68
  const radius = Math.min(w.value * 0.38, cy * 0.92)
  const angle = Math.PI * (180 - 180 * gaugeRatio.value) / 180
  return {
    cx,
    cy,
    radius,
    needleX: cx + radius * 0.86 * Math.cos(angle),
    needleY: cy - radius * 0.86 * Math.sin(angle),
    valueY: cy - radius * 0.28,
  }
})

function arcPath(fromDeg: number, toDeg: number, radius: number): string {
  const cx = gauge.value.cx
  const cy = gauge.value.cy
  const point = (deg: number) => {
    const a = (Math.PI * (180 - deg)) / 180
    return [cx + radius * Math.cos(a), cy - radius * Math.sin(a)]
  }
  const [x1, y1] = point(fromDeg)
  const [x2, y2] = point(toDeg)
  const large = Math.abs(toDeg - fromDeg) > 180 ? 1 : 0
  return `M ${x1.toFixed(2)} ${y1.toFixed(2)} A ${radius.toFixed(2)} ${radius.toFixed(2)} 0 ${large} 1 ${x2.toFixed(2)} ${y2.toFixed(2)}`
}

const gaugeTrack = computed(() => arcPath(0, 180, gauge.value.radius))
const gaugeArc = computed(() => arcPath(0, 180 * gaugeRatio.value, gauge.value.radius))

const treemapCells = computed(() => {
  const items = values.value
    .map((value, index) => ({ value: Math.max(value, 0), index }))
    .sort((a, b) => b.value - a.value)
  const total = items.reduce((sum, item) => sum + item.value, 0)
  if (total <= 0) return []

  const cells: { i: number; x: number; y: number; w: number; h: number }[] = []
  const split = (
    slice: { value: number; index: number }[],
    x: number,
    y: number,
    width: number,
    height: number,
    vertical: boolean,
    depth: number,
  ) => {
    if (!slice.length) return
    if (slice.length === 1) {
      cells.push({ i: slice[0].index, x, y, w: width, h: height })
      return
    }
    const sum = slice.reduce((acc, item) => acc + item.value, 0)
    const half = sum / 2
    let cut = 1
    let running = 0
    for (let i = 0; i < slice.length - 1; i += 1) {
      running += slice[i].value
      cut = i + 1
      if (running >= half) break
    }
    const first = slice.slice(0, cut)
    const second = slice.slice(cut)
    const firstShare = sum <= 0 ? 0.5 : first.reduce((acc, item) => acc + item.value, 0) / sum
    if (vertical) {
      const firstHeight = height * firstShare
      split(first, x, y, width, firstHeight, depth % 2 === 0, depth + 1)
      split(second, x, y + firstHeight, width, height - firstHeight, depth % 2 === 0, depth + 1)
    } else {
      const firstWidth = width * firstShare
      split(first, x, y, firstWidth, height, depth % 2 === 0, depth + 1)
      split(second, x + firstWidth, y, width - firstWidth, height, depth % 2 === 0, depth + 1)
    }
  }

  split(items, plot.value.left, plot.value.top, plot.value.w, plot.value.h, true, 0)

  return cells.map((cell) => ({
    i: cell.i,
    x: cell.x + 1,
    y: cell.y + 1,
    w: Math.max(cell.w - 2, 1),
    h: Math.max(cell.h - 2, 1),
    color: palette.value[cell.i % palette.value.length],
    name: (categories.value[cell.i] ?? '').slice(0, 8),
    label: (labels.value[cell.i] ?? '').slice(0, 8),
    title: `${categories.value[cell.i] ?? ''}：${labels.value[cell.i] ?? ''}`,
  }))
})

// ---------------------------------------------------------------- heatmap

const heatLeft = 74
const heatTop = 8
const heatW = computed(() => Math.max(1, w.value - heatLeft - 12))
const heatH = computed(() => Math.max(1, h.value - heatTop - 40))

const heatRowCategories = computed(() => props.rowCategories || [])
const heatCellsRaw = computed(() => props.heatCells || [])

const heatCellRects = computed(() => {
  const cells = heatCellsRaw.value
  if (!cells.length) return []
  const rowLabels = heatRowCategories.value
  const colCount = categories.value.length || 1
  const rowCount = rowLabels.length || 1
  const cellW = heatW.value / colCount
  const cellH = heatH.value / rowCount
  const max = Math.max(1, ...cells.map((cell) => Number(cell.value) || 0))
  return cells.map((cell) => {
    const ratio = Math.min(1, Math.max(0, (Number(cell.value) || 0) / max))
    const opacity = 0.08 + 0.87 * ratio
    return {
      key: `${cell.x}-${cell.y}`,
      x: heatLeft + cellW * cell.x + 1,
      y: heatTop + cellH * cell.y + 1,
      w: Math.max(cellW - 2, 1),
      h: Math.max(cellH - 2, 1),
      opacity,
      showText: cellW >= 44 && cellH >= 22,
      label: String(cell.label ?? '').slice(0, 9),
      title: `${categories.value[cell.x] ?? ''} · ${rowLabels[cell.y] ?? ''}：${cell.label ?? ''}`,
    }
  })
})

const heatXLabels = computed(() => {
  const count = categories.value.length || 1
  const cellW = heatW.value / count
  const step = xAxisSkip.value + 1
  const result: { i: number; x: number; text: string }[] = []
  for (let i = 0; i < categories.value.length; i += step) {
    result.push({
      i,
      x: heatLeft + cellW * i + cellW / 2,
      text: String(categories.value[i] ?? '').slice(0, 8),
    })
  }
  return result
})

const heatYLabels = computed(() => {
  const count = heatRowCategories.value.length || 1
  const cellH = heatH.value / count
  return heatRowCategories.value.map((text, i) => ({
    i,
    y: heatTop + cellH * i + cellH / 2 + 4,
    text: String(text ?? '').slice(0, 10),
  }))
})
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

.chart-grid-line {
  stroke: var(--rs-ink-100);
}

.chart-link-line {
  stroke: var(--rs-ink-300);
}

.chart-gauge-track {
  stroke: var(--rs-ink-100);
}

.axis {
  fill: var(--rs-ink-400);
}

.value {
  fill: var(--rs-ink-600);
}

.chart-empty {
  height: 100%;
  display: flex;
  align-items: center;
  justify-content: center;
  color: var(--rs-ink-400);
  font-size: 13px;
}
</style>
