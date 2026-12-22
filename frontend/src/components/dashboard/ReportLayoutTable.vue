<template>
  <div class="layout-table-wrap" :class="{ 'layout-table-fill': fill }">
    <table
      v-if="(layout?.rows || []).length"
      class="layout-table"
      :style="{ minWidth: totalWidth + 'px' }"
    >
      <colgroup>
        <col
          v-for="(column, index) in layout.columns || []"
          :key="index"
          :style="{ width: (column.width || 120) + 'px' }"
        />
      </colgroup>
      <tbody>
        <tr
          v-for="(row, rowIndex) in layout.rows"
          :key="rowIndex"
          :class="'layout-row-' + (row.kind || 'detail')"
          :style="row.height ? { height: row.height + 'px' } : undefined"
        >
          <td
            v-for="(cell, cellIndex) in row.cells || []"
            :key="cellIndex"
            :colspan="cell.colSpan > 1 ? cell.colSpan : undefined"
            :rowspan="cell.rowSpan > 1 ? cell.rowSpan : undefined"
            :style="cellStyle(cell)"
          >{{ cell.text }}</td>
        </tr>
      </tbody>
    </table>
    <div v-else class="layout-table-empty">{{ $t('暂无数据') }}</div>
  </div>
</template>

<script setup lang="ts">
import { computed } from 'vue'

const props = defineProps<{
  layout: any
  fill?: boolean
}>()

const totalWidth = computed(() =>
  (props.layout?.columns || []).reduce((sum: number, column: any) => sum + (Number(column?.width) || 120), 0),
)

function cellStyle(cell: any) {
  return {
    textAlign: cell.align || 'left',
    verticalAlign: cell.verticalAlign || 'middle',
    fontWeight: cell.bold ? 600 : undefined,
    fontStyle: cell.italic ? 'italic' : undefined,
    fontSize: cell.fontSize ? cell.fontSize + 'px' : undefined,
    color: cell.color || undefined,
    backgroundColor: cell.backgroundColor || undefined,
  }
}
</script>

<style scoped>
.layout-table-wrap {
  width: 100%;
  overflow: auto;
}

.layout-table-fill {
  height: 100%;
}

.layout-table {
  width: 100%;
  border-collapse: collapse;
  table-layout: fixed;
  font-size: 12px;
  font-variant-numeric: tabular-nums;
}

.layout-table td {
  padding: 5px 8px;
  overflow: hidden;
  color: var(--rs-text-primary);
  text-overflow: ellipsis;
  white-space: nowrap;
  border-bottom: 1px solid var(--rs-line-soft);
}

.layout-table tr.layout-row-header td {
  font-weight: 600;
  color: var(--rs-text-regular);
  background: var(--rs-ink-50);
}

.layout-table tr.layout-row-subtotal td,
.layout-table tr.layout-row-summary td {
  font-weight: 600;
  background: var(--rs-ink-50);
}

.layout-table tr.layout-row-footer td {
  color: var(--rs-text-secondary);
}

.layout-table-empty {
  display: flex;
  align-items: center;
  justify-content: center;
  height: 100%;
  min-height: 80px;
  font-size: 12px;
  color: var(--rs-text-placeholder);
}
</style>
