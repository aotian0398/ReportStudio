<template>
  <div class="dash-card" :class="{ 'dash-card--fixed-content': fixedContent }" :style="[frameStyle, contentStyle]">
    <div class="card-inner" :style="innerStyle">
      <v-progress-linear v-if="loading && hasData" class="card-refresh-bar" indeterminate color="primary" height="2" />
      <div v-if="card.title" class="card-title" :style="titleStyle">{{ card.title }}</div>
      <div class="card-body">
        <div v-if="loading && !hasData" class="card-empty">{{ $t('加载中…') }}</div>
        <div v-else-if="error" class="card-error">{{ error }}</div>
        <template v-else-if="card.type === 'metric'">
          <div class="metric" :style="{ alignItems: alignItems, textAlign: card.align }">
            <div
              class="metric-value"
              :style="{ fontSize: (card.valueSize || 42) + 'px' }"
            >{{ (card.prefix || '') + (metric?.display || t('暂无')) + (card.suffix || '') }}</div>
            <div v-if="metric?.unit" class="metric-unit">{{ metric.unit }}</div>
          </div>
        </template>

        <template v-else-if="card.type === 'chart'">
          <DashChart
            :chart-type="card.chartType"
            :categories="metric?.categories || []"
            :values="metric?.values || []"
            :labels="metric?.valueLabels || []"
            :series="metric?.series || []"
            :points="metric?.points || []"
            :row-categories="metric?.rowCategories || []"
            :heat-cells="metric?.heatCells || []"
            :x-axis="metric?.xAxis"
            :y-axis="metric?.yAxis"
            :size-axis="metric?.sizeAxis"
            :color="chartColor"
            :series-colors="card.seriesColors || []"
            :smooth-line="!!card.smoothLine"
            :show-legend="card.showLegend !== false"
            :legend-position="card.legendPosition || 'auto'"
            :legend-offset="card.legendOffset ?? 6"
            :legend-offset-spec="card.legendOffsetSpec || ''"
            :show-values="!!card.showValues"
            :x-axis-skip="card.xAxisSkip || 0"
            @select="$emit('select', $event)"
          />
        </template>

        <template v-else-if="card.type === 'table'">
          <ReportLayoutTable v-if="table?.layout" :layout="table.layout" fill />
          <div v-else-if="table && visibleTableColumns.length" class="table-wrap">
            <table :style="{ fontSize: (card.fontSize || 12) + 'px' }">
              <colgroup v-if="visibleTableColumns.some((column) => (columnWidth(column.index) || 0) > 0)">
                <col
                  v-for="column in visibleTableColumns"
                  :key="'cw' + column.index"
                  :style="columnWidth(column.index) ? { width: columnWidth(column.index) + 'px' } : undefined"
                />
              </colgroup>
              <thead>
                <tr>
                  <th v-for="(column, vi) in visibleTableColumns" :key="column.index" :style="[frozenStyle(vi, true), cellAlignStyle]">{{ column.name }}</th>
                </tr>
              </thead>
              <tbody>
                <tr
                  v-for="(row, ri) in table.rows || []"
                  :key="ri"
                  :class="{ 'summary-row': ri === table.summaryRowIndex }"
                  :style="ri === table.summaryRowIndex && table.summaryRowBold ? { fontWeight: 600 } : undefined"
                >
                  <td
                    v-for="(column, vi) in visibleTableColumns"
                    :key="column.index"
                    :style="[cellStyle(ri, column.index), frozenStyle(vi, false), cellAlignStyle]"
                  >{{ row[column.index] }}</td>
                </tr>
              </tbody>
            </table>
          </div>
          <div v-if="table?.truncated" class="table-note">{{ tableNoteText }}</div>
        </template>

        <template v-else-if="card.type === 'text'">
          <div class="text-content" :style="textStyle">{{ renderedText }}</div>
        </template>

        <template v-else-if="card.type === 'param'">
          <div class="param-content" @pointerdown.stop @click.stop>
            <div class="param-label">{{ card.paramLabel || card.paramName || t('参数') }}</div>
            <v-switch
              v-if="paramInput === 'bool'"
              :model-value="currentParam === 'true' || currentParam === '1' || currentParam === '是'"
              density="compact"
              hide-details
              color="primary"
              @update:model-value="(value) => emit('update:param', value ? 'true' : 'false')"
            />
            <v-select
              v-else-if="paramInput === 'select'"
              :model-value="paramMultiple ? multiParamValues : currentParam"
              :items="paramSelectOptions"
              item-title="title"
              item-value="value"
              :multiple="paramMultiple"
              chips
              closable-chips
              density="compact"
              variant="outlined"
              hide-details
              @update:model-value="onSelectParam"
            />
            <v-text-field
              v-else
              :model-value="paramFieldValue()"
              :type="paramFieldType()"
              density="compact"
              variant="outlined"
              hide-details
              @update:model-value="emitParam"
            />
          </div>
        </template>

        <template v-else-if="card.type === 'image'">
          <img v-if="imageUrl" class="card-image" :src="imageUrl" :style="{ objectFit: card.fit === 'contain' ? 'contain' : 'cover' }" alt="" />
          <div v-else class="image-empty">{{ $t('未选择图片') }}</div>
        </template>

        <div v-else class="card-empty">{{ $t('未知卡片类型') }}</div>
      </div>
    </div>
  </div>
</template>

<script setup lang="ts">
import { computed } from 'vue'
import DashChart from './DashChart.vue'
import { useUiStore } from '../../stores/ui'
import { ALL_VALUE, dateParamHasTime, dateParamInputValue, enumSelection, normalizeAllSelection, normalizeDateParamInput, parameterOptionTitle, withAllOption } from '../../lib/parameters'
import { t } from '../../i18n'
import {
  cardBackgroundMode,
  cardBorderColorCss,
  cardTextColorMode,
  fontFamilyCss,
  usesLegacyFixedContent,
} from '../../lib/dashboardStyle'
import ReportLayoutTable from './ReportLayoutTable.vue'

const props = defineProps<{
  card: any
  data?: any
  preview?: boolean
  loading?: boolean
  /// Current value of a parameter card (owned by the designer's dashboard.Params).
  paramValue?: string
}>()

const emit = defineEmits<{
  (e: 'update:param', value: string): void
  (e: 'select', payload: { index: number; label: string }): void
}>()

const ui = useUiStore()

const currentParam = computed(() => {
  const raw = String(props.paramValue ?? props.card?.paramDefault ?? '')
  const input = props.data?.paramInput || props.card?.paramInput || 'text'
  return input === 'select' && !raw.trim() ? ALL_VALUE : raw
})

/// The evaluator resolves the control from the project parameter type; fall back to the card.
const paramInput = computed(() => props.data?.paramInput || props.card?.paramInput || 'text')

const paramSelectOptions = computed(() => {
  const resolved = props.data?.paramOptions
  const raw = Array.isArray(resolved) && resolved.length ? resolved : (props.card?.paramOptions || [])
  return withAllOption(Array.isArray(raw) ? raw : []).map((value) => ({ value, title: parameterOptionTitle(value) }))
})

const paramMultiple = computed(() => !!(props.data?.paramMultiple ?? props.card?.paramMultiple))

const multiParamValues = computed<string[]>(() => {
  const values = props.data?.paramValues
  if (Array.isArray(values) && values.length) return values.map((item: any) => String(item ?? ''))
  return enumSelection(currentParam.value, true)
})

function onSelectParam(value: unknown) {
  if (paramMultiple.value) {
    const nextRaw = Array.isArray(value) ? value.map((item) => String(item ?? '')) : (value ? [String(value)] : [])
    const next = normalizeAllSelection(nextRaw, multiParamValues.value)
    emit('update:param', JSON.stringify(next))
    return
  }
  emit('update:param', String(value ?? '').trim() || ALL_VALUE)
}

function paramFieldType() {
  if (paramInput.value !== 'date') return paramInput.value === 'number' ? 'number' : 'text'
  return dateParamHasTime(currentParam.value) ? 'datetime-local' : 'date'
}

function paramFieldValue() {
  return paramInput.value === 'date' ? dateParamInputValue(currentParam.value) : currentParam.value
}

function emitParam(value: unknown) {
  const text = paramInput.value === 'date' ? normalizeDateParamInput(value) : String(value ?? '')
  emit('update:param', text)
}

const metric = computed(() => props.data?.metric)

/// True once this card has data — a refresh keeps the old content visible instead of flashing "加载中".
const hasData = computed(() => {
  const data = props.data
  return !!(data && (data.metric || data.table || data.placeholders || data.paramValue !== undefined))
})
const table = computed(() => props.data?.table)

const titleStyle = computed(() => ({
  textAlign: props.card.titleAlign === 'center' || props.card.titleAlign === 'right'
    ? props.card.titleAlign
    : 'left',
}))

const cellAlignStyle = computed(() => ({
  textAlign: props.card.cellAlign === 'center' || props.card.cellAlign === 'right'
    ? props.card.cellAlign
    : 'left',
}))

const visibleTableColumns = computed<{ name: string; index: number }[]>(() => {
  const data = table.value
  if (!data || !Array.isArray(data.columns)) return []
  const hidden = new Set((props.card.hiddenColumns || []).map((name: any) => String(name).toLowerCase()))
  return data.columns
    .map((name: any, index: number) => ({ name: String(name), index }))
    .filter((column: { name: string }) => !hidden.has(column.name.toLowerCase()))
})

const tableNoteText = computed(() => {
  const data = table.value
  if (!data) return ''
  const summaryCount = Number(data.summaryRowIndex) >= 0 ? 1 : 0
  const totalData = data.dataRowCount !== undefined && data.dataRowCount !== null
    ? Number(data.dataRowCount)
    : Math.max(0, Number(data.totalRows || 0) - summaryCount)
  const displayed = data.displayedDataRows !== undefined && data.displayedDataRows !== null
    ? Number(data.displayedDataRows)
    : Math.max(0, (data.rows || []).length - summaryCount)
  const from = Number(data.startRow) > 0 ? Number(data.startRow) : 1
  if (displayed <= 0) {
    return t('共 {total} 行数据，起始行 {from} 超出范围', { total: totalData, from })
  }
  return t('共 {total} 行数据，显示第 {from}–{to} 行', {
    total: totalData,
    from,
    to: from + displayed - 1,
  })
})

function columnWidth(index: number): number | null {
  const width = (table.value?.widths || [])[index]
  return width && Number(width) > 0 ? Number(width) : null
}

const backgroundMode = computed(() => cardBackgroundMode(props.card))
const textColorMode = computed(() => cardTextColorMode(props.card))
const fixedContent = computed(() => usesLegacyFixedContent(props.card))
const chartColor = computed(() => String(props.card.chartColor || '').trim() || ui.primary)

/// Frozen columns: the first N stick to the left while the rest scrolls.
function frozenOffset(column: number) {
  const widths = visibleTableColumns.value.map((item) => columnWidth(item.index) || 120)
  let offset = 0
  for (let i = 0; i < column; i += 1) offset += widths[i] || 120
  return offset
}

/// Returns a style string (Vue accepts it for :style) or undefined when the column is not frozen.
function frozenStyle(column: number, header: boolean): string | undefined {
  const freeze = Number(table.value?.freezeColumns || 0)
  if (column >= freeze) return undefined
  const card = props.card
  const mode = backgroundMode.value
  const rawBg = String(card?.background || '').trim()
  const bodyBg = card?.transparent
    ? 'var(--rs-dash-canvas-bg)'
    : mode === 'theme'
      ? 'var(--rs-dash-card-bg)'
      : mode === 'primary'
        ? 'var(--rs-dash-card-primary-bg)'
        : (rawBg || 'var(--rs-dash-card-bg)')
  const background = header ? 'var(--rs-ink-50)' : bodyBg
  return `position:sticky;left:${frozenOffset(column)}px;z-index:${header ? 3 : 2};background:${background}`
}

/// Column-level colour presets arrive as a parallel hex grid (null = keep the default colour).
function cellStyle(row: number, column: number) {
  const color = table.value?.colors?.[row]?.[column]
  return color ? { color: '#' + color } : undefined
}
const error = computed(() => props.data?.error || '')

const alignItems = computed(() => {
  if (props.card.align === 'center') return 'center'
  if (props.card.align === 'right') return 'flex-end'
  return 'flex-start'
})

const frameStyle = computed(() => {
  const card = props.card
  const mode = backgroundMode.value
  const rawBg = String(card.background || '').trim()
  const background = card.transparent
    ? 'transparent'
    : mode === 'theme'
      ? 'var(--rs-dash-card-bg)'
      : mode === 'primary'
        ? 'var(--rs-dash-card-primary-bg)'
        : (rawBg || 'var(--rs-dash-card-bg)')
  const hasBorder = !!card.borderMode || !!String(card.borderColor || '').trim()
  const border = hasBorder ? `1px solid ${cardBorderColorCss(card)}` : 'none'
  return {
    background,
    border,
    borderRadius: Math.max(0, Math.min(48, card.cornerRadius ?? 10)) + 'px',
    boxShadow: card.transparent || card.shadow === false ? 'none' : '0 6px 18px rgba(15,23,42,.08)',
  }
})

const contentStyle = computed(() => {
  const card = props.card
  const style: Record<string, string> = { fontFamily: fontFamilyCss(card.fontFamily) }
  const mode = textColorMode.value
  const color = mode === 'primary'
    ? 'var(--rs-primary)'
    : mode === 'custom'
      ? String(card.color || '').trim()
      : ''
  if (color) {
    for (const key of ['--rs-ink-900', '--rs-ink-600', '--rs-ink-500', '--rs-ink-400']) style[key] = color
  }
  return style
})

const innerStyle = computed(() => ({
  padding: Math.max(0, Math.min(64, props.card.padding ?? 16)) + 'px',
}))

const renderedText = computed(() => {
  const text = props.card.text || ''
  const map = props.data?.placeholders || {}
  const keyOf = (key: string) =>
    Object.keys(map).find((k) => k.toLowerCase() === key.toLowerCase()) ?? ''
  return text.replace(/\{\{\s*([A-Za-z0-9_.-]{1,40})\s*\}\}/g, (whole: string, key: string) => {
    const found = keyOf(key)
    return found ? String(map[found]) : whole
  })
})

const textStyle = computed(() => ({
  fontSize: Math.max(8, Math.min(96, props.card.fontSize || 15)) + 'px',
  textAlign: props.card.align || 'left',
  fontWeight: props.card.bold ? 700 : 400,
  fontStyle: props.card.italic ? 'italic' : 'normal',
}))

const imageUrl = computed(() => {
  const name = props.card.imageName
  return name ? `/api/images/${encodeURIComponent(name)}` : ''
})
</script>

<style scoped>
.dash-card {
  width: 100%;
  height: 100%;
  overflow: hidden;
  color: var(--rs-ink-900);
  transition: box-shadow 0.12s ease;
}

/* Legacy cards with a custom background keep the fixed light content palette. */
.dash-card--fixed-content {
  --rs-ink-900: var(--rs-ink-fixed-900);
  --rs-ink-600: var(--rs-ink-fixed-600);
  --rs-ink-500: var(--rs-ink-fixed-500);
  --rs-ink-400: var(--rs-ink-fixed-400);
  --rs-ink-300: var(--rs-ink-fixed-300);
  --rs-ink-100: var(--rs-ink-fixed-100);
  --rs-ink-50: var(--rs-ink-fixed-50);
  --rs-line-soft: var(--rs-line-fixed-soft);
  --rs-row-alt: var(--rs-row-fixed-alt);
  --rs-danger-deep: var(--rs-danger-fixed-deep);
  --rs-danger-bg: var(--rs-danger-fixed-bg);
}

.card-inner {
  position: relative;
  height: 100%;
  padding: 16px;
  display: flex;
  flex-direction: column;
  gap: 8px;
  overflow: hidden;
}

.card-title {
  flex: 0 0 auto;
  font-size: 13px;
  font-weight: 600;
  color: var(--rs-ink-500);
  letter-spacing: 0.02em;
  white-space: nowrap;
  overflow: hidden;
  text-overflow: ellipsis;
}

.card-body {
  flex: 1 1 auto;
  min-height: 0;
  position: relative;
}

.card-error {
  height: 100%;
  display: flex;
  align-items: center;
  justify-content: center;
  padding: 8px;
  text-align: center;
  font-size: 12px;
  color: var(--rs-danger-deep);
  background: var(--rs-danger-bg);
  border-radius: 8px;
  white-space: pre-wrap;
}

.card-empty {
  height: 100%;
  display: flex;
  align-items: center;
  justify-content: center;
  color: var(--rs-ink-400);
  font-size: 13px;
}

.metric {
  height: 100%;
  display: flex;
  flex-direction: column;
  justify-content: center;
  gap: 6px;
}

.metric-value {
  font-weight: 700;
  line-height: 1.12;
  letter-spacing: -0.02em;
  word-break: break-all;
  color: var(--rs-ink-900);
}

.metric-unit {
  font-size: 13px;
  color: var(--rs-ink-400);
}

.text-content {
  height: 100%;
  overflow: hidden;
  line-height: 1.55;
  white-space: pre-wrap;
  word-break: break-word;
}

.card-image {
  width: 100%;
  height: 100%;
  display: block;
  border-radius: 6px;
}

.image-empty {
  height: 100%;
  display: flex;
  align-items: center;
  justify-content: center;
  border: 1px dashed var(--rs-ink-300);
  border-radius: 6px;
  color: var(--rs-ink-400);
  font-size: 13px;
}

.table-wrap {
  height: 100%;
  overflow: auto;
}

.table-wrap table {
  width: 100%;
  border-collapse: collapse;
  font-variant-numeric: tabular-nums;
}

.table-wrap th {
  position: sticky;
  top: 0;
  background: var(--rs-ink-50);
  color: var(--rs-ink-600);
  font-weight: 600;
  text-align: left;
}

.table-wrap th,
.table-wrap td {
  padding: 5px 8px;
  border-bottom: 1px solid var(--rs-line-soft);
  white-space: nowrap;
}

.table-wrap tbody tr:nth-child(even) {
  background: var(--rs-row-alt);
}

.table-wrap tbody tr.summary-row {
  background: var(--rs-ink-50);
  font-weight: 600;
}

.table-note {
  flex: 0 0 auto;
  font-size: 11px;
  color: var(--rs-ink-400);
  padding-top: 4px;
}

.param-content {
  display: flex;
  flex-direction: column;
  gap: 6px;
  justify-content: center;
  height: 100%;
}

.param-label {
  font-size: 12px;
  opacity: 0.65;
}
.card-refresh-bar {
  position: absolute;
  top: 0;
  left: 0;
  right: 0;
  z-index: 3;
}
</style>
