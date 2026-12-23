<template>
  <div class="rs-page">
    <div class="rs-page-header">
      <div>
        <h1 class="rs-page-title">{{ $t('表格布局') }}</h1>
        <p class="rs-page-subtitle">{{ $t('为数据表格设计多级表头、合并单元格、分组小计与表尾，供报告设计器表格卡片复用。') }}</p>
      </div>
      <div class="rs-page-actions">
        <v-btn variant="outlined" prepend-icon="mdi-refresh" :loading="loading" @click="load">{{ $t('刷新') }}</v-btn>
        <v-btn color="primary" prepend-icon="mdi-plus" @click="openNew">{{ $t('新增表格布局') }}</v-btn>
      </div>
    </div>

    <div class="rs-search-card">
      <div class="rs-search-row">
        <v-select
          v-model="projectFilter"
          :items="projectOptions"
          :item-title="projectFilterTitle"
          :label="$t('按项目筛选')"
          density="compact"
          variant="outlined"
          hide-details
          prepend-inner-icon="mdi-folder-outline"
          class="rs-filter-select"
          @update:model-value="onProjectChange"
        />
        <v-text-field
          v-model="keyword"
          :label="$t('搜索表格布局')"
          :placeholder="$t('名称、ID 或说明')"
          density="compact"
          variant="outlined"
          hide-details
          clearable
          prepend-inner-icon="mdi-magnify"
          class="rs-search-input"
        />
        <v-spacer />
        <span class="rs-count">{{ $t('共') }} <b>{{ filteredLayouts.length }}</b> {{ $t('个表格布局') }}</span>
      </div>
    </div>

    <v-card class="rs-list-card">
      <v-card-title class="rs-table-toolbar">
        <span>{{ $t('布局列表') }}</span>
        <v-btn size="small" color="primary" variant="flat" prepend-icon="mdi-plus" @click="openNew">{{ $t('新增表格布局') }}</v-btn>
      </v-card-title>
      <v-card-text>
        <v-progress-linear v-if="loading" indeterminate color="primary" rounded />
        <v-alert v-else-if="error" type="error" variant="tonal" class="ma-4">{{ error }}</v-alert>
        <div v-else-if="!filteredLayouts.length" class="rs-empty">
          <div class="rs-empty-icon">
            <v-icon icon="mdi-table-cog" size="30" />
          </div>
          <div class="rs-empty-title">{{ keyword || projectFilter !== '全部项目' ? $t('没有匹配的表格布局') : $t('还没有表格布局') }}</div>
          <div class="rs-empty-text">{{ $t('选择数据表格后生成基础网格，再合并表头、绑定字段或添加分组小计。') }}</div>
          <v-btn class="mt-4" color="primary" prepend-icon="mdi-plus" @click="openNew">{{ $t('新增表格布局') }}</v-btn>
        </div>
        <v-table v-else>
          <thead>
            <tr>
              <th style="min-width: 240px">{{ $t('名称') }}</th>
              <th style="width: 160px">ID</th>
              <th style="width: 120px">{{ $t('项目') }}</th>
              <th style="width: 190px">{{ $t('数据表格') }}</th>
              <th style="width: 150px">{{ $t('布局规模') }}</th>
              <th style="width: 170px">{{ $t('操作') }}</th>
            </tr>
          </thead>
          <tbody>
            <tr v-for="layout in filteredLayouts" :key="layout.id">
              <td>
                <div class="rs-name-cell">
                  <div class="rs-file-icon teal">
                    <v-icon icon="mdi-table-cog" size="18" />
                  </div>
                  <div style="min-width: 0">
                    <div class="name">{{ layout.name }}</div>
                    <div class="sub">{{ layout.description || $t('暂无说明') }}</div>
                  </div>
                </div>
              </td>
              <td><span class="rs-code">{{ layout.id }}</span></td>
              <td><v-chip size="x-small" variant="tonal" color="primary">{{ layout.project || '默认项目' }}</v-chip></td>
              <td class="text-medium-emphasis">{{ tableName(layout.tableId) }}</td>
              <td class="text-medium-emphasis">
                <template v-if="layout.pivot">
                  <v-chip size="x-small" variant="tonal" color="secondary">{{ $t('透视') }}</v-chip>
                </template>
                <template v-else>{{ (layout.columns || []).length }} {{ $t('列') }} · {{ (layout.rows || []).length }} {{ $t('行') }}</template>
              </td>
              <td>
                <div class="rs-row-actions">
                  <v-btn size="small" variant="text" prepend-icon="mdi-pencil-outline" @click="openEdit(layout)">{{ $t('设计') }}</v-btn>
                  <v-menu location="bottom end">
                    <template #activator="{ props }">
                      <v-btn v-bind="props" size="small" variant="text" icon="mdi-download-outline" :title="$t('导出')" />
                    </template>
                    <v-list density="compact">
                      <v-list-item :title="$t('导出 Excel')" @click="exportLayout(layout, 'xlsx')" />
                      <v-list-item :title="$t('导出 Word')" @click="exportLayout(layout, 'docx')" />
                      <v-list-item :title="$t('导出 HTML')" @click="exportLayout(layout, 'html')" />
                    </v-list>
                  </v-menu>
                  <v-btn size="small" variant="text" color="error" icon="mdi-delete-outline" :title="$t('删除')" @click="remove(layout)" />
                </div>
              </td>
            </tr>
          </tbody>
        </v-table>
      </v-card-text>
    </v-card>

    <v-dialog v-model="editorOpen" max-width="1440" persistent>
      <v-card class="layout-editor-card">
        <v-card-title>
          <div class="dialog-title-row">
            <div>
              {{ editing ? $t('设计表格布局') : $t('新增表格布局') }}
              <div class="dialog-subtitle">{{ $t('支持多级表头合并、明细纵向合并、分组小计、合计行与表尾。') }}</div>
            </div>
            <v-btn variant="text" icon="mdi-close" size="small" :disabled="saving" @click="editorOpen = false" />
          </div>
        </v-card-title>
        <v-card-text class="layout-editor-body">
          <v-alert v-if="modalError" type="error" variant="tonal" density="compact" class="mb-3">{{ modalError }}</v-alert>
          <div class="rs-form-grid mb-3">
            <v-text-field v-model="form.name" :label="$t('布局名称')" density="compact" variant="outlined" hide-details />
            <v-text-field v-model="form.id" :label="$t('布局 ID（新建可留空）')" :disabled="editing" density="compact" variant="outlined" hide-details />
            <v-select v-model="form.project" :items="projectChoices" :label="$t('所属项目')" density="compact" variant="outlined" hide-details />
            <v-select v-model="form.tableId" :items="tableSelectOptions" :label="$t('数据表格')" density="compact" variant="outlined" hide-details />
          </div>
          <v-text-field v-model="form.description" :label="$t('说明（可选）')" density="compact" variant="outlined" hide-details class="mb-3" />

          <div class="d-flex align-center ga-3 mb-2 flex-wrap">
            <v-switch v-model="pivotEnabled" color="primary" density="compact" hide-details :label="$t('交叉表 / 透视布局')" />
            <span class="text-caption rs-muted">{{ $t('启用后按行字段、列字段和值字段在预览 / 导出时动态生成行列，忽略下方手工网格。') }}</span>
          </div>

          <template v-if="pivotEnabled">
            <div class="rs-form-grid mb-3">
              <v-combobox
                v-model="form.pivot.rowFields"
                :items="fieldOptions"
                multiple
                chips
                :label="$t('行字段（可多个）')"
                density="compact"
                variant="outlined"
                hide-details
              />
              <v-combobox
                v-model="form.pivot.columnField"
                :items="fieldOptions"
                :label="$t('列字段')"
                density="compact"
                variant="outlined"
                hide-details
                clearable
              />
              <v-text-field
                v-model="form.pivot.nullLabel"
                :label="$t('空值显示（可选）')"
                placeholder="(空)"
                density="compact"
                variant="outlined"
                hide-details
              />
            </div>
            <div class="d-flex ga-4 mb-2 flex-wrap">
              <v-checkbox v-model="form.pivot.showRowTotals" density="compact" hide-details :label="$t('行合计列')" />
              <v-checkbox v-model="form.pivot.showColumnTotals" density="compact" hide-details :label="$t('列合计行')" />
            </div>
            <div v-for="(value, vi) in form.pivot.values" :key="vi" class="d-flex ga-2 align-center mb-2 flex-wrap">
              <v-combobox
                v-model="value.field"
                :items="fieldOptions"
                :label="$t('值字段')"
                density="compact"
                variant="outlined"
                hide-details
                style="min-width: 160px"
              />
              <v-select
                v-model="value.agg"
                :items="aggOptions"
                item-title="title"
                item-value="value"
                :label="$t('聚合')"
                density="compact"
                variant="outlined"
                hide-details
                style="max-width: 140px"
              />
              <v-text-field v-model="value.label" :label="$t('显示名称（可选）')" density="compact" variant="outlined" hide-details style="max-width: 180px" />
              <v-text-field v-model="value.format" :label="$t('格式（可选）')" density="compact" variant="outlined" hide-details style="max-width: 140px" />
              <v-btn
                icon="mdi-delete-outline"
                size="small"
                variant="text"
                color="error"
                :disabled="form.pivot.values.length <= 1"
                @click="form.pivot.values.splice(vi, 1)"
              />
            </div>
            <div class="d-flex ga-2 align-center flex-wrap mb-3">
              <v-btn
                size="small"
                variant="outlined"
                prepend-icon="mdi-plus"
                :disabled="form.pivot.values.length >= 8"
                @click="form.pivot.values.push({ field: '', agg: 'sum', label: '', format: '' })"
              >{{ $t('添加值字段') }}</v-btn>
              <v-spacer />
              <v-btn size="small" variant="tonal" prepend-icon="mdi-eye-outline" :loading="previewLoading" @click="previewLayout">{{ $t('预览') }}</v-btn>
              <v-btn size="small" color="primary" prepend-icon="mdi-content-save" :loading="saving" @click="save">{{ $t('保存') }}</v-btn>
            </div>
          </template>

          <template v-else>
          <div class="layout-editor-toolbar">
            <v-btn size="small" variant="tonal" color="primary" prepend-icon="mdi-auto-fix" :loading="generating" @click="generateFromTable">{{ $t('从表格生成布局') }}</v-btn>
            <v-btn size="small" variant="outlined" prepend-icon="mdi-table-row-plus-after" @click="addRow('header')">{{ $t('添加表头行') }}</v-btn>
            <v-btn size="small" variant="outlined" prepend-icon="mdi-table-row-plus-after" @click="addRow('detail')">{{ $t('添加明细行') }}</v-btn>
            <v-btn size="small" variant="outlined" prepend-icon="mdi-table-row-plus-after" @click="addRow('subtotal')">{{ $t('添加小计行') }}</v-btn>
            <v-btn size="small" variant="outlined" prepend-icon="mdi-table-row-plus-after" @click="addRow('summary')">{{ $t('添加合计行') }}</v-btn>
            <v-btn size="small" variant="outlined" prepend-icon="mdi-table-row-plus-after" @click="addRow('footer')">{{ $t('添加表尾行') }}</v-btn>
            <v-divider vertical class="mx-1" />
            <v-btn size="small" variant="outlined" prepend-icon="mdi-table-column-plus-after" @click="addColumn">{{ $t('加一列') }}</v-btn>
            <v-btn size="small" variant="outlined" prepend-icon="mdi-table-column-remove" @click="removeColumn">{{ $t('删除末列') }}</v-btn>
            <v-spacer />
            <v-btn size="small" variant="tonal" prepend-icon="mdi-eye-outline" :loading="previewLoading" @click="previewLayout">{{ $t('预览') }}</v-btn>
            <v-btn size="small" color="primary" prepend-icon="mdi-content-save" :loading="saving" @click="save">{{ $t('保存') }}</v-btn>
          </div>

          <div class="layout-editor-main">
            <div class="layout-editor-grid-wrap">
              <div v-if="!form.rows.length" class="rs-empty">
                <div class="rs-empty-text">{{ $t('还没有行，点击「从表格生成布局」或上方按钮添加行。') }}</div>
              </div>
              <table v-else class="layout-editor-grid">
                <colgroup>
                  <col style="width: 112px" />
                  <col v-for="(column, ci) in form.columns" :key="column.id || ci" :style="{ width: (column.width || 120) + 'px' }" />
                </colgroup>
                <tbody>
                  <tr
                    v-for="(row, ri) in form.rows"
                    :key="row.id || ri"
                    :class="{ 'row-selected': ri === selectedRowIndex }"
                  >
                    <th class="layout-row-head" @click="selectRow(ri)">
                      <span>{{ rowKindLabel(row.kind) }}</span>
                      <span class="layout-row-index">#{{ ri + 1 }}</span>
                    </th>
                    <td
                      v-for="slot in editorGrid[ri] || []"
                      :key="slot.key"
                      :colspan="slot.colSpan > 1 ? slot.colSpan : undefined"
                      :rowspan="slot.rowSpan > 1 ? slot.rowSpan : undefined"
                      class="layout-editor-cell"
                      :class="{
                        selected: !slot.placeholder && ri === selectedRowIndex && slot.cellIndex === selectedCellIndex,
                        placeholder: slot.placeholder,
                        ['cell-kind-' + (slot.cell?.kind || 'empty')]: true,
                        ['row-' + (row.kind || 'detail')]: true,
                      }"
                      :style="slot.placeholder ? undefined : cellEditorStyle(slot.cell)"
                      @click="selectSlot(ri, slot)"
                    >
                      <template v-if="slot.placeholder">
                        <v-icon icon="mdi-plus" size="14" />
                      </template>
                      <template v-else>
                        <span class="cell-label">{{ cellLabel(slot.cell) }}</span>
                        <span
                          v-if="(slot.cell?.colSpan || 1) > 1 || (slot.cell?.rowSpan || 1) > 1"
                          class="cell-span-badge"
                        >{{ slot.cell?.colSpan || 1 }}×{{ slot.cell?.rowSpan || 1 }}</span>
                      </template>
                    </td>
                  </tr>
                </tbody>
              </table>
            </div>

            <aside class="layout-inspector">
              <template v-if="selectedRow">
                <div class="prop-title">{{ $t('行设置') }}</div>
                <div class="inspector-row-actions">
                  <v-btn size="x-small" variant="text" prepend-icon="mdi-arrow-up" :disabled="selectedRowIndex <= 0" @click="moveRow(selectedRowIndex, -1)">{{ $t('上移') }}</v-btn>
                  <v-btn size="x-small" variant="text" prepend-icon="mdi-arrow-down" :disabled="selectedRowIndex >= form.rows.length - 1" @click="moveRow(selectedRowIndex, 1)">{{ $t('下移') }}</v-btn>
                  <v-btn size="x-small" variant="text" color="error" prepend-icon="mdi-delete-outline" @click="removeRow(selectedRowIndex)">{{ $t('删除行') }}</v-btn>
                </div>
                <div class="prop-grid">
                  <v-select v-model="selectedRow.kind" :items="rowKindOptions" item-title="title" item-value="value" :label="$t('行类型')" density="compact" variant="outlined" hide-details />
                  <v-text-field v-model.number="selectedRow.height" type="number" :label="$t('行高 px')" density="compact" variant="outlined" hide-details />
                </div>
                <template v-if="selectedRow.kind === 'subtotal'">
                  <v-combobox
                    v-model="selectedRow.groupBy"
                    :items="fieldOptions"
                    :label="$t('分组合计字段')"
                    density="compact"
                    variant="outlined"
                    hide-details
                    class="prop-field"
                    clearable
                  />
                </template>
                <template v-if="selectedRow.kind === 'header' || selectedRow.kind === 'detail'">
                  <v-checkbox
                    v-if="selectedRow.kind === 'header'"
                    v-model="selectedRow.repeatOnPage"
                    :label="$t('跨页时重复该表头行')"
                    density="compact"
                    hide-details
                    class="prop-field"
                  />
                </template>

                <template v-if="selectedCell">
                  <div class="prop-title">{{ $t('单元格设置') }}</div>
                  <div class="text-caption rs-muted mb-2">
                    {{ $t('第 {row} 行，第 {col} 列', { row: selectedRowIndex + 1, col: (selectedCell.col || 0) + 1 }) }}
                    · {{ selectedCell.colSpan || 1 }} × {{ selectedCell.rowSpan || 1 }}
                  </div>
                  <div class="inspector-merge-actions mb-2">
                    <v-btn size="x-small" variant="outlined" @click="mergeRight">{{ $t('合并右侧') }}</v-btn>
                    <v-btn size="x-small" variant="outlined" @click="mergeDown">{{ $t('合并下方') }}</v-btn>
                    <v-btn size="x-small" variant="outlined" @click="splitCell">{{ $t('拆分') }}</v-btn>
                  </div>
                  <v-select
                    v-model="selectedCell.kind"
                    :items="cellKindOptions"
                    item-title="title"
                    item-value="value"
                    :label="$t('内容类型')"
                    density="compact"
                    variant="outlined"
                    hide-details
                    class="prop-field"
                  />
                  <v-text-field
                    v-if="!selectedCell.kind || selectedCell.kind === 'text'"
                    v-model="selectedCell.text"
                    :label="$t('文本')"
                    density="compact"
                    variant="outlined"
                    hide-details
                    class="prop-field"
                  />
                  <v-combobox
                    v-if="selectedCell.kind === 'field' || selectedCell.kind === 'aggregate'"
                    v-model="selectedCell.field"
                    :items="fieldOptions"
                    :label="$t('字段')"
                    density="compact"
                    variant="outlined"
                    hide-details
                    class="prop-field"
                    clearable
                  />
                  <div v-if="selectedCell.kind === 'aggregate'" class="prop-grid">
                    <v-select
                      v-model="selectedCell.agg"
                      :items="aggOptions"
                      item-title="title"
                      item-value="value"
                      :label="$t('聚合')"
                      density="compact"
                      variant="outlined"
                      hide-details
                    />
                    <v-text-field
                      v-model="selectedCell.format"
                      :label="$t('覆盖格式')"
                      density="compact"
                      variant="outlined"
                      hide-details
                    />
                  </div>
                  <v-text-field
                    v-if="selectedCell.kind === 'field'"
                    v-model="selectedCell.format"
                    :label="$t('覆盖格式（可选）')"
                    density="compact"
                    variant="outlined"
                    hide-details
                    class="prop-field"
                  />
                  <v-combobox
                    v-if="selectedRow.kind === 'detail'"
                    v-model="selectedCell.rowSpanGroup"
                    :items="fieldOptions"
                    :label="$t('纵向合并字段（可选）')"
                    density="compact"
                    variant="outlined"
                    hide-details
                    class="prop-field"
                    clearable
                  />
                  <div class="prop-grid">
                    <v-select v-model="selectedCell.align" :items="alignOptions" item-title="title" item-value="value" :label="$t('对齐')" density="compact" variant="outlined" hide-details />
                    <v-select v-model="selectedCell.verticalAlign" :items="verticalOptions" item-title="title" item-value="value" :label="$t('垂直对齐')" density="compact" variant="outlined" hide-details />
                  </div>
                  <div class="prop-grid">
                    <v-checkbox v-model="selectedCell.bold" :label="$t('加粗')" density="compact" hide-details />
                    <v-checkbox v-model="selectedCell.italic" :label="$t('斜体')" density="compact" hide-details />
                  </div>
                  <div class="prop-grid">
                    <v-text-field v-model.number="selectedCell.fontSize" type="number" min="6" max="72" :label="$t('字号 px（可选）')" density="compact" variant="outlined" hide-details />
                    <v-text-field v-model="selectedCell.color" :label="$t('文字颜色（如 #303133）')" density="compact" variant="outlined" hide-details />
                  </div>
                  <v-text-field v-model="selectedCell.backgroundColor" :label="$t('背景色（如 #f8fafc，可留空）')" density="compact" variant="outlined" hide-details class="prop-field" />
                </template>
                <div v-else class="text-caption rs-muted mt-3">{{ $t('点击网格中的单元格编辑绑定、合并与样式。') }}</div>
              </template>
              <div v-else class="text-caption rs-muted">{{ $t('点击左侧网格的行或单元格开始编辑。') }}</div>
            </aside>
          </div>
          </template>
        </v-card-text>
      </v-card>
    </v-dialog>

    <v-dialog v-model="previewOpen" max-width="1180">
      <v-card>
        <v-card-title>
          <div class="dialog-title-row">
            <div>{{ $t('布局预览') }}<div class="dialog-subtitle">{{ form.name || $t('未命名布局') }}</div></div>
            <v-btn variant="text" icon="mdi-close" size="small" @click="previewOpen = false" />
          </div>
        </v-card-title>
        <v-card-text>
          <v-alert v-if="previewError" type="error" variant="tonal" class="mb-3">{{ previewError }}</v-alert>
          <v-progress-linear v-if="previewLoading" indeterminate color="primary" class="mb-3" />
          <div v-if="previewData" class="layout-preview-box">
            <ReportLayoutTable :layout="previewData" />
          </div>
          <v-alert v-if="previewData?.warnings?.length" type="warning" variant="tonal" density="compact" class="mt-3">
            <div v-for="(warning, i) in previewData.warnings" :key="i">{{ warning }}</div>
          </v-alert>
        </v-card-text>
      </v-card>
    </v-dialog>
  </div>
</template>

<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import { apiFetch } from '../lib/api'
import { locale, t as tr } from '../i18n'
import { projectFilterTitle, useProjectFilter } from '../lib/projectFilter'
import ReportLayoutTable from '../components/dashboard/ReportLayoutTable.vue'

const loading = ref(true)
const error = ref('')
const layouts = ref<any[]>([])
const tables = ref<any[]>([])
const keyword = ref('')
const { projectFilter, projectOptions, projectChoices, setProjectNames, onProjectChange } = useProjectFilter()

const editorOpen = ref(false)
const editing = ref(false)
const saving = ref(false)
const generating = ref(false)
const modalError = ref('')
const previewOpen = ref(false)
const previewLoading = ref(false)
const previewError = ref('')
const previewData = ref<any>(null)
const selectedRowIndex = ref(-1)
const selectedCellIndex = ref(-1)
const pivotEnabled = ref(false)
const form = ref<any>(emptyForm())

const rowKindOptions = computed(() => [
  { title: tr('表头'), value: 'header' },
  { title: tr('明细'), value: 'detail' },
  { title: tr('小计'), value: 'subtotal' },
  { title: tr('合计'), value: 'summary' },
  { title: tr('表尾'), value: 'footer' },
])
const cellKindOptions = computed(() => [
  { title: tr('文本'), value: 'text' },
  { title: tr('字段'), value: 'field' },
  { title: tr('聚合'), value: 'aggregate' },
])
const aggOptions = computed(() => [
  { title: tr('求和'), value: 'sum' },
  { title: tr('计数'), value: 'count' },
  { title: tr('去重计数'), value: 'countDistinct' },
  { title: tr('平均值'), value: 'avg' },
  { title: tr('最小值'), value: 'min' },
  { title: tr('最大值'), value: 'max' },
])
const alignOptions = computed(() => [
  { title: tr('左对齐'), value: 'left' },
  { title: tr('居中'), value: 'center' },
  { title: tr('右对齐'), value: 'right' },
])
const verticalOptions = computed(() => [
  { title: tr('顶部'), value: 'top' },
  { title: tr('居中'), value: 'middle' },
  { title: tr('底部'), value: 'bottom' },
])

function emptyForm() {
  return {
    id: '',
    name: '',
    project: '默认项目',
    tableId: '',
    description: '',
    columns: [
      { id: 'c1', width: 140 },
      { id: 'c2', width: 120 },
      { id: 'c3', width: 120 },
    ],
    rows: [],
    pivot: emptyPivot(),
    version: 0,
  }
}

function emptyPivot() {
  return {
    rowFields: [] as string[],
    columnField: '',
    values: [{ field: '', agg: 'sum', label: '', format: '' }],
    showRowTotals: true,
    showColumnTotals: true,
    nullLabel: '',
  }
}

function normalizePivotForm(value: any) {
  const pivot = value ? clone(value) : emptyPivot()
  pivot.rowFields = Array.isArray(pivot.rowFields) ? pivot.rowFields : []
  pivot.columnField = pivot.columnField || ''
  pivot.values = Array.isArray(pivot.values) && pivot.values.length
    ? pivot.values.map((item: any) => ({
        field: item?.field || '',
        agg: item?.agg || 'sum',
        label: item?.label || '',
        format: item?.format || '',
      }))
    : [{ field: '', agg: 'sum', label: '', format: '' }]
  pivot.showRowTotals = pivot.showRowTotals !== false
  pivot.showColumnTotals = pivot.showColumnTotals !== false
  pivot.nullLabel = pivot.nullLabel || ''
  return pivot
}

function layoutPayload() {
  const copy = clone(form.value)
  delete copy.pivotEnabled
  if (!pivotEnabled.value) {
    copy.pivot = null
  } else {
    copy.pivot = normalizePivotForm(copy.pivot)
    copy.pivot.rowFields = (copy.pivot.rowFields || []).map((value: string) => String(value || '').trim()).filter(Boolean)
    copy.pivot.values = (copy.pivot.values || []).map((value: any) => ({
      field: String(value.field || '').trim(),
      agg: value.agg || 'sum',
      label: String(value.label || '').trim() || null,
      format: String(value.format || '').trim() || null,
    }))
  }
  return copy
}

function clone<T>(value: T): T {
  return JSON.parse(JSON.stringify(value))
}

function projectTables(project: string) {
  return tables.value.filter((table) => (table.project || '默认项目') === (project || '默认项目'))
}

const tableSelectOptions = computed(() =>
  projectTables(form.value.project).map((table) => ({ title: `${table.name}（${table.id}）`, value: table.id })),
)

const selectedTable = computed(() =>
  tables.value.find((table) => table.id === form.value.tableId || table.name === form.value.tableId),
)

const fieldOptions = computed<string[]>(() => {
  const table = selectedTable.value
  if (!table) return []
  const names = (table.columns || [])
    .map((column: any) => (typeof column === 'string' ? column : column?.name))
    .filter(Boolean)
    .map(String)
  const group = String(table.groupBy || '').trim()
  if (group) names.unshift(group.slice(group.lastIndexOf('.') + 1))
  return Array.from(new Set(names))
})

const filteredLayouts = computed(() => {
  let items = layouts.value
  if (projectFilter.value !== '全部项目') {
    items = items.filter((layout) => (layout.project || '默认项目') === projectFilter.value)
  }
  const query = keyword.value.trim().toLowerCase()
  if (query) {
    items = items.filter((layout) =>
      [layout.name, layout.id, layout.description, layout.tableId].some((value) =>
        String(value || '').toLowerCase().includes(query),
      ),
    )
  }
  return items
})

const selectedRow = computed(() => form.value.rows?.[selectedRowIndex.value] || null)
const selectedCell = computed(() => selectedRow.value?.cells?.[selectedCellIndex.value] || null)

const editorGrid = computed(() => {
  const rows = form.value.rows || []
  const columns = form.value.columns || []
  const colCount = Math.max(1, columns.length)
  const occupied = rows.map(() => Array(colCount).fill(false))
  const anchors: any[][] = rows.map(() => [])
  rows.forEach((row: any, ri: number) => {
    for (const raw of row.cells || []) {
      const col = Math.max(0, Math.min(Number(raw.col) || 0, colCount - 1))
      const colSpan = Math.max(1, Math.min(Number(raw.colSpan) || 1, colCount - col))
      const rowSpan = Math.max(1, Math.min(Number(raw.rowSpan) || 1, rows.length - ri))
      let overlap = false
      for (let r = ri; r < ri + rowSpan && !overlap; r += 1) {
        for (let c = col; c < col + colSpan; c += 1) {
          if (occupied[r]?.[c]) { overlap = true; break }
        }
      }
      if (overlap) continue
      for (let r = ri; r < ri + rowSpan; r += 1) {
        for (let c = col; c < col + colSpan; c += 1) occupied[r][c] = true
      }
      raw.col = col
      raw.colSpan = colSpan
      raw.rowSpan = rowSpan
      anchors[ri].push({ cell: raw, col, colSpan, rowSpan })
    }
  })
  return rows.map((row: any, ri: number) => {
    const slots: any[] = []
    let c = 0
    while (c < colCount) {
      const anchor = anchors[ri].find((item: any) => item.col === c && !slots.some((slot: any) => slot.cell === item.cell))
      if (anchor) {
        const cellIndex = row.cells.indexOf(anchor.cell)
        slots.push({
          key: `a-${ri}-${cellIndex}-${c}`,
          placeholder: false,
          cell: anchor.cell,
          cellIndex,
          col: c,
          colSpan: anchor.colSpan,
          rowSpan: anchor.rowSpan,
        })
        c += anchor.colSpan
        continue
      }
      if (!occupied[ri][c]) {
        slots.push({
          key: `p-${ri}-${c}`,
          placeholder: true,
          cell: null,
          cellIndex: -1,
          col: c,
          colSpan: 1,
          rowSpan: 1,
        })
        c += 1
        continue
      }
      c += 1
    }
    return slots
  })
})

function rowKindLabel(kind: string) {
  return rowKindOptions.value.find((item) => item.value === kind)?.title || tr('明细')
}

function tableName(id: string) {
  if (!id) return tr('未绑定')
  return tables.value.find((table) => table.id === id || table.name === id)?.name || id
}

function cellLabel(cell: any) {
  if (!cell) return ''
  if (cell.kind === 'field') return `{${cell.field || tr('字段')}}`
  if (cell.kind === 'aggregate') return `${cell.agg || 'sum'}(${cell.field || '*'})`
  return cell.text || ''
}

function cellEditorStyle(cell: any) {
  return {
    textAlign: cell?.align || 'left',
    verticalAlign: cell?.verticalAlign || 'middle',
    fontWeight: cell?.bold ? 600 : undefined,
    fontStyle: cell?.italic ? 'italic' : undefined,
    fontSize: cell?.fontSize ? cell.fontSize + 'px' : undefined,
    color: cell?.color || undefined,
    backgroundColor: cell?.backgroundColor || undefined,
  }
}

function selectRow(ri: number) {
  selectedRowIndex.value = ri
  selectedCellIndex.value = -1
}

function selectSlot(ri: number, slot: any) {
  selectedRowIndex.value = ri
  if (slot.placeholder) {
    addCellAt(ri, slot.col)
  } else {
    selectedCellIndex.value = slot.cellIndex
  }
}

function addCellAt(ri: number, col: number) {
  const row = form.value.rows[ri]
  if (!row) return
  row.cells = row.cells || []
  const cell = {
    col,
    colSpan: 1,
    rowSpan: 1,
    kind: 'text',
    text: '',
    field: '',
    agg: 'sum',
    format: '',
    align: row.kind === 'header' ? 'center' : 'left',
    verticalAlign: 'middle',
    backgroundColor: '',
    color: '',
    bold: row.kind === 'header',
    italic: false,
    fontSize: null,
    rowSpanGroup: '',
  }
  row.cells.push(cell)
  selectedRowIndex.value = ri
  selectedCellIndex.value = row.cells.length - 1
}

function nextColumnId() {
  let index = (form.value.columns?.length || 0) + 1
  let id = `c${index}`
  const used = new Set((form.value.columns || []).map((column: any) => column.id))
  while (used.has(id)) id = `c${++index}`
  return id
}

function nextRowId() {
  let index = (form.value.rows?.length || 0) + 1
  let id = `r${index}`
  const used = new Set((form.value.rows || []).map((row: any) => row.id))
  while (used.has(id)) id = `r${++index}`
  return id
}

function defaultCellFor(ri: number, col: number) {
  const rowKind = form.value.rows[ri]?.kind || 'detail'
  const field = fieldOptions.value[Math.min(col, fieldOptions.value.length - 1)] || ''
  const detailField = form.value.rows
    .find((row: any) => row.kind === 'detail')
    ?.cells?.find((cell: any) => Number(cell.col) === col)?.field || field
  if (rowKind === 'header') {
    return {
      col, colSpan: 1, rowSpan: 1, kind: 'text',
      text: field || tr('列 {n}', { n: col + 1 }),
      align: 'center', verticalAlign: 'middle', bold: true, italic: false,
    }
  }
  if (rowKind === 'detail') {
    return {
      col, colSpan: 1, rowSpan: 1, kind: 'field', field,
      align: 'left', verticalAlign: 'middle', bold: false, italic: false,
    }
  }
  if (rowKind === 'subtotal' || rowKind === 'summary') {
    const isLabel = col === 0
    return {
      col, colSpan: 1, rowSpan: 1,
      kind: isLabel ? 'text' : 'aggregate',
      text: isLabel ? (rowKind === 'subtotal' ? tr('小计') : tr('合计')) : '',
      field: detailField,
      agg: 'sum',
      align: isLabel ? 'left' : 'right', verticalAlign: 'middle', bold: true, italic: false,
    }
  }
  return {
    col, colSpan: 1, rowSpan: 1, kind: 'text', text: '',
    align: 'left', verticalAlign: 'middle', bold: false, italic: false,
  }
}

function addRow(kind: string) {
  if (kind === 'detail' && form.value.rows.some((row: any) => row.kind === 'detail')) {
    modalError.value = tr('布局只能包含一个明细行模板')
    return
  }
  if (kind === 'summary' && form.value.rows.some((row: any) => row.kind === 'summary')) {
    modalError.value = tr('布局只能包含一个合计行')
    return
  }
  const groupBy = kind === 'subtotal' ? guessGroupField() : ''
  const row: any = {
    id: nextRowId(),
    kind,
    groupBy,
    repeatOnPage: true,
    height: null,
    cells: [],
  }
  form.value.rows.push(row)
  const ri = form.value.rows.length - 1
  row.cells = (form.value.columns || []).map((_: any, ci: number) => defaultCellFor(ri, ci))
  modalError.value = ''
  selectedRowIndex.value = ri
  selectedCellIndex.value = row.cells.length ? 0 : -1
}

function removeRow(index: number) {
  if (index < 0 || index >= form.value.rows.length) return
  form.value.rows.splice(index, 1)
  selectedRowIndex.value = Math.min(index, form.value.rows.length - 1)
  selectedCellIndex.value = -1
}

function moveRow(index: number, delta: number) {
  const target = index + delta
  if (index < 0 || target < 0 || index >= form.value.rows.length || target >= form.value.rows.length) return
  const rows = form.value.rows
  ;[rows[index], rows[target]] = [rows[target], rows[index]]
  if (selectedRowIndex.value === index) selectedRowIndex.value = target
  else if (selectedRowIndex.value === target) selectedRowIndex.value = index
  selectedCellIndex.value = -1
}

function addColumn() {
  const index = form.value.columns.length
  form.value.columns.push({ id: nextColumnId(), width: 120 })
  form.value.rows.forEach((row: any, ri: number) => {
    const covered = (row.cells || []).some((cell: any) => {
      const start = Number(cell.col) || 0
      return start <= index && start + Math.max(1, Number(cell.colSpan) || 1) > index
    })
    if (!covered) {
      row.cells = row.cells || []
      row.cells.push(defaultCellFor(ri, index))
    }
  })
}

function removeColumn() {
  if (form.value.columns.length <= 1) {
    modalError.value = tr('表格布局至少需要 1 列')
    return
  }
  const last = form.value.columns.length - 1
  form.value.columns.splice(last, 1)
  const colCount = form.value.columns.length
  form.value.rows.forEach((row: any) => {
    row.cells = (row.cells || []).filter((cell: any) => (Number(cell.col) || 0) < colCount)
    for (const cell of row.cells) {
      const col = Math.max(0, Math.min(Number(cell.col) || 0, colCount - 1))
      cell.col = col
      cell.colSpan = Math.max(1, Math.min(Number(cell.colSpan) || 1, colCount - col))
    }
  })
  selectedRowIndex.value = -1
  selectedCellIndex.value = -1
  modalError.value = ''
}

function ensureSelectedRow() {
  if (selectedRowIndex.value < 0 || selectedRowIndex.value >= form.value.rows.length) {
    modalError.value = tr('请先选择一行')
    return false
  }
  return true
}

function ensureSelectedCell() {
  if (!ensureSelectedRow()) return false
  if (!selectedCell.value) {
    modalError.value = tr('请先选择一个单元格')
    return false
  }
  return true
}

function mergeRight() {
  if (!ensureSelectedCell()) return
  const row = selectedRow.value
  const cell = selectedCell.value
  const targetCol = (Number(cell.col) || 0) + Math.max(1, Number(cell.colSpan) || 1)
  const target = (row.cells || []).find((item: any) => Number(item.col) === targetCol)
  if (!target) {
    modalError.value = tr('右侧没有可合并的单元格')
    return
  }
  if ((Number(target.rowSpan) || 1) !== (Number(cell.rowSpan) || 1)) {
    modalError.value = tr('右侧单元格的跨行数不同，无法合并')
    return
  }
  cell.colSpan = Math.max(1, Number(cell.colSpan) || 1) + Math.max(1, Number(target.colSpan) || 1)
  row.cells = row.cells.filter((item: any) => item !== target)
  selectedCellIndex.value = row.cells.indexOf(cell)
  modalError.value = ''
}

function mergeDown() {
  if (!ensureSelectedCell()) return
  const ri = selectedRowIndex.value
  const row = selectedRow.value
  const next = form.value.rows[ri + 1]
  if (!['header', 'footer'].includes(row.kind)) {
    modalError.value = tr('只有表头行 / 表尾行可以跨行合并')
    return
  }
  if (!next || next.kind !== row.kind) {
    modalError.value = tr('下方行与当前行类型不同，无法向下合并')
    return
  }
  const cell = selectedCell.value
  const col = Number(cell.col) || 0
  const target = (next.cells || []).find((item: any) => Number(item.col) === col)
  if (!target) {
    modalError.value = tr('下方没有可合并的单元格')
    return
  }
  if ((Number(target.colSpan) || 1) !== (Number(cell.colSpan) || 1)) {
    modalError.value = tr('下方单元格的跨列数不同，无法合并')
    return
  }
  cell.rowSpan = Math.max(1, Number(cell.rowSpan) || 1) + Math.max(1, Number(target.rowSpan) || 1)
  next.cells = next.cells.filter((item: any) => item !== target)
  modalError.value = ''
}

function splitCell() {
  if (!ensureSelectedCell()) return
  const ri = selectedRowIndex.value
  const row = selectedRow.value
  const cell = selectedCell.value
  const col = Number(cell.col) || 0
  const colSpan = Math.max(1, Number(cell.colSpan) || 1)
  const rowSpan = Math.max(1, Number(cell.rowSpan) || 1)
  if (colSpan === 1 && rowSpan === 1 && !cell.rowSpanGroup) {
    modalError.value = tr('当前单元格没有合并')
    return
  }
  const base = {
    text: '', field: '', agg: 'sum', format: '',
    align: cell.align || 'left', verticalAlign: cell.verticalAlign || 'middle',
    backgroundColor: cell.backgroundColor || '', color: cell.color || '',
    bold: !!cell.bold, italic: !!cell.italic, fontSize: cell.fontSize || null,
    kind: 'text', rowSpanGroup: '',
  }
  cell.colSpan = 1
  cell.rowSpan = 1
  if (row.kind === 'detail') cell.rowSpanGroup = ''
  for (let r = 0; r < rowSpan; r += 1) {
    const targetRow = form.value.rows[ri + r]
    if (!targetRow) continue
    targetRow.cells = targetRow.cells || []
    for (let c = 0; c < colSpan; c += 1) {
      if (r === 0 && c === 0) continue
      const targetCol = col + c
      const exists = (targetRow.cells || []).some((item: any) => {
        const start = Number(item.col) || 0
        return start <= targetCol && start + Math.max(1, Number(item.colSpan) || 1) > targetCol
      })
      if (!exists) targetRow.cells.push({ ...base, col: targetCol, colSpan: 1, rowSpan: 1 })
    }
  }
  selectedCellIndex.value = row.cells.indexOf(cell)
  modalError.value = ''
}

function guessGroupField() {
  const table = selectedTable.value
  const group = String(table?.groupBy || '').trim()
  if (group) return group.slice(group.lastIndexOf('.') + 1)
  return fieldOptions.value[0] || ''
}

async function generateFromTable() {
  if (!form.value.tableId) {
    modalError.value = tr('请先选择数据表格')
    return
  }
  generating.value = true
  modalError.value = ''
  try {
    let columns: { name: string; type?: string }[] = []
    const table = selectedTable.value
    try {
      const response = await apiFetch<any>('/api/sources/columns', {
        method: 'POST',
        body: JSON.stringify({ id: table?.id || form.value.tableId, kind: 'table', params: {} }),
      })
      columns = (response?.columns || []).map((column: any) => ({
        name: typeof column === 'string' ? column : column?.name,
        type: typeof column === 'string' ? '' : column?.type,
      })).filter((column: any) => !!column.name)
    } catch {
      columns = []
    }
    if (!columns.length) {
      columns = (table?.columns || [])
        .map((column: any) => ({
          name: typeof column === 'string' ? column : column?.name,
          type: typeof column === 'string' ? '' : column?.type,
        }))
        .filter((column: any) => !!column.name)
      const group = String(table?.groupBy || '').trim()
      if (group) {
        const field = group.slice(group.lastIndexOf('.') + 1)
        if (!columns.some((column: any) => column.name === field)) columns.unshift({ name: field, type: 'Text' })
      }
    }
    if (!columns.length) {
      modalError.value = tr('无法读取数据表格的列，请确认表格定义')
      return
    }
    form.value.columns = columns.map((column, index) => ({
      id: `c${index + 1}`,
      width: String(column.type || '').toLowerCase() === 'number' ? 100 : 140,
    }))
    const headerCells = columns.map((column, index) => ({
      col: index, colSpan: 1, rowSpan: 1, kind: 'text', text: column.name,
      align: 'center', verticalAlign: 'middle', bold: true, italic: false,
    }))
    const detailCells = columns.map((column, index) => ({
      col: index, colSpan: 1, rowSpan: 1, kind: 'field', field: column.name,
      align: String(column.type || '').toLowerCase() === 'number' ? 'right' : 'left',
      verticalAlign: 'middle', bold: false, italic: false,
    }))
    form.value.rows = [
      { id: nextRowId(), kind: 'header', repeatOnPage: true, height: null, cells: headerCells },
      { id: nextRowId(), kind: 'detail', repeatOnPage: true, height: null, cells: detailCells },
    ]
    selectedRowIndex.value = 0
    selectedCellIndex.value = 0
  } catch (e: any) {
    modalError.value = e?.message || tr('生成布局失败')
  } finally {
    generating.value = false
  }
}

function openNew() {
  editing.value = false
  modalError.value = ''
  previewData.value = null
  const project = projectFilter.value !== '全部项目' ? projectFilter.value : '默认项目'
  const firstTable = projectTables(project)[0] || tables.value[0]
  pivotEnabled.value = false
  form.value = {
    ...emptyForm(),
    project,
    tableId: firstTable?.id || '',
    version: 0,
  }
  selectedRowIndex.value = -1
  selectedCellIndex.value = -1
  editorOpen.value = true
}

function openEdit(layout: any) {
  editing.value = true
  modalError.value = ''
  previewData.value = null
  const copy = clone(layout)
  copy.columns = copy.columns?.length ? copy.columns : emptyForm().columns
  copy.rows = copy.rows || []
  pivotEnabled.value = !!copy.pivot
  copy.pivot = normalizePivotForm(copy.pivot)
  form.value = copy
  selectedRowIndex.value = -1
  selectedCellIndex.value = -1
  editorOpen.value = true
}

async function previewLayout() {
  previewError.value = ''
  previewData.value = null
  if (!form.value.tableId) {
    previewError.value = tr('请先选择数据表格')
    previewOpen.value = true
    return
  }
  previewLoading.value = true
  previewOpen.value = true
  try {
    previewData.value = await apiFetch<any>('/api/table-layouts/preview', {
      method: 'POST',
      body: JSON.stringify({ layout: layoutPayload(), params: {} }),
    })
  } catch (e: any) {
    previewError.value = e?.message || tr('预览失败')
  } finally {
    previewLoading.value = false
  }
}

async function save() {
  modalError.value = ''
  if (!form.value.name?.trim()) {
    modalError.value = tr('请填写布局名称')
    return
  }
  if (!form.value.tableId) {
    modalError.value = tr('请选择数据表格')
    return
  }
  if (!pivotEnabled.value && !(form.value.columns || []).length) {
    modalError.value = tr('表格布局至少需要 1 列')
    return
  }
  saving.value = true
  try {
    await apiFetch('/api/table-layouts', {
      method: 'POST',
      body: JSON.stringify(layoutPayload()),
    })
    editorOpen.value = false
    await load()
  } catch (e: any) {
    modalError.value = e?.message || tr('保存失败')
  } finally {
    saving.value = false
  }
}

async function exportLayout(layout: any, format: 'xlsx' | 'docx' | 'html') {
  error.value = ''
  try {
    const res = await fetch(`/api/table-layouts/${encodeURIComponent(layout.id)}/export?format=${format}`, {
      credentials: 'include',
      headers: { 'Accept-Language': locale.value },
    })
    if (!res.ok) {
      let message = tr('导出失败: {status}', { status: res.status })
      try {
        const data = await res.json()
        if (data?.error) message = data.error
      } catch {
        // keep the status message
      }
      throw new Error(message)
    }
    const disposition = res.headers.get('Content-Disposition') || ''
    const match = /filename\*=UTF-8''([^;]+)/i.exec(disposition) || /filename="?([^";]+)"?/i.exec(disposition)
    const name = match ? decodeURIComponent(match[1]) : `${layout.name || layout.id}.${format}`
    const blob = await res.blob()
    const href = URL.createObjectURL(blob)
    const link = document.createElement('a')
    link.href = href
    link.download = name
    document.body.appendChild(link)
    link.click()
    link.remove()
    setTimeout(() => URL.revokeObjectURL(href), 1000)
  } catch (e: any) {
    error.value = e?.message || tr('导出失败')
  }
}

async function remove(layout: any) {
  if (!confirm(tr('删除表格布局「{name}」？引用它的表格卡片会显示错误。', { name: layout.name }))) return
  try {
    await apiFetch(`/api/table-layouts/${encodeURIComponent(layout.id)}`, { method: 'DELETE' })
    await load()
  } catch (e: any) {
    error.value = e?.message || tr('删除失败')
  }
}

async function load() {
  loading.value = true
  error.value = ''
  try {
    const state = await apiFetch<any>('/api/state')
    layouts.value = state.tableLayouts || []
    tables.value = state.tables || []
    setProjectNames([
      ...(state.projects || []).map((project: any) => project?.name ?? project),
      ...(state.tableLayouts || []).map((layout: any) => layout.project || '默认项目'),
    ])
  } catch (e: any) {
    error.value = e?.message || tr('加载表格布局失败')
  } finally {
    loading.value = false
  }
}

onMounted(load)
</script>

<style scoped>
.layout-editor-card {
  display: flex;
  flex-direction: column;
  max-height: 94vh;
}

.layout-editor-body {
  overflow-y: auto;
}

.layout-editor-toolbar {
  display: flex;
  flex-wrap: wrap;
  gap: 8px;
  align-items: center;
  padding: 8px;
  margin-bottom: 10px;
  background: var(--rs-bg-light);
  border: 1px solid var(--rs-border-lighter);
  border-radius: 8px;
}

.layout-editor-main {
  display: flex;
  gap: 12px;
  align-items: flex-start;
}

.layout-editor-grid-wrap {
  flex: 1 1 auto;
  min-width: 0;
  overflow: auto;
  border: 1px solid var(--rs-border);
  border-radius: 8px;
}

.layout-editor-grid {
  width: 100%;
  border-collapse: collapse;
  table-layout: fixed;
  font-size: 12px;
}

.layout-editor-grid th,
.layout-editor-grid td {
  padding: 6px 8px;
  border: 1px solid var(--rs-border-light);
}

.layout-row-head {
  position: sticky;
  left: 0;
  z-index: 1;
  cursor: pointer;
  color: var(--rs-text-secondary);
  text-align: left;
  background: var(--rs-bg-light);
}

.layout-row-index {
  display: block;
  font-size: 10px;
  color: var(--rs-text-placeholder);
}

.layout-editor-grid tr.row-selected .layout-row-head {
  color: var(--rs-primary);
  background: var(--rs-primary-light);
}

.layout-editor-cell {
  position: relative;
  min-width: 70px;
  height: 38px;
  overflow: hidden;
  cursor: pointer;
  background: var(--rs-surface);
}

.layout-editor-cell.row-header {
  background: var(--rs-ink-50);
}

.layout-editor-cell.row-subtotal,
.layout-editor-cell.row-summary {
  background: var(--rs-ink-50);
}

.layout-editor-cell.selected {
  outline: 2px solid var(--rs-primary);
  outline-offset: -2px;
}

.layout-editor-cell.placeholder {
  color: var(--rs-text-placeholder);
  text-align: center;
  background: var(--rs-bg-light);
}

.cell-label {
  display: block;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}

.cell-span-badge {
  position: absolute;
  right: 3px;
  bottom: 1px;
  padding: 0 3px;
  font-size: 9px;
  line-height: 1.4;
  color: var(--rs-primary-deep);
  background: var(--rs-primary-lighter);
  border-radius: 3px;
}

.layout-inspector {
  flex: 0 0 300px;
  width: 300px;
  padding: 10px;
  background: var(--rs-bg-light);
  border: 1px solid var(--rs-border-lighter);
  border-radius: 8px;
}

.layout-inspector :deep(.prop-title) {
  margin-top: 10px;
}

.layout-inspector :deep(.prop-title:first-child) {
  margin-top: 0;
}

.inspector-row-actions,
.inspector-merge-actions {
  display: flex;
  flex-wrap: wrap;
  gap: 4px;
  margin-bottom: 8px;
}

.layout-preview-box {
  padding: 12px;
  overflow: auto;
  background: var(--rs-surface);
  border: 1px solid var(--rs-border-lighter);
  border-radius: 8px;
}
</style>
