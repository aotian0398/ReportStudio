<template>
  <div class="rs-page">
    <div class="rs-page-header">
      <div>
        <h1 class="rs-page-title">{{ $t('度量值') }}</h1>
        <p class="rs-page-subtitle">{{ $t('维护基础、派生与 SQL 度量值，支持条件筛选、分组序列与在线试算。') }}</p>
      </div>
      <div class="rs-page-actions">
        <v-btn variant="outlined" prepend-icon="mdi-camera-outline" @click="openSnapshots">{{ $t('保存为快照') }}</v-btn>
        <v-btn variant="outlined" prepend-icon="mdi-refresh" :loading="loading" @click="load">{{ $t('刷新') }}</v-btn>
        <v-btn color="primary" prepend-icon="mdi-plus" @click="openNew">{{ $t('新增度量值') }}</v-btn>
      </div>
    </div>

    <div class="rs-search-card">
      <div class="rs-search-row">
        <v-select
          v-model="projectFilter"
          :items="projectOptions" :item-title="projectFilterTitle"
          :label="$t('按项目筛选')"
          density="compact"
          variant="outlined"
          hide-details
          prepend-inner-icon="mdi-folder-outline"
          class="rs-filter-select"
          @update:model-value="onProjectChange"
        />
        <v-select
          v-model="typeFilter"
          :items="typeOptions"
          :label="$t('按类型筛选')"
          density="compact"
          variant="outlined"
          hide-details
          prepend-inner-icon="mdi-shape-outline"
          class="rs-filter-select"
          @update:model-value="onProjectChange"
        />
        <v-text-field
          v-model="keyword"
          :label="$t('搜索度量值')"
          :placeholder="$t('名称、ID 或说明')"
          density="compact"
          variant="outlined"
          hide-details
          clearable
          prepend-inner-icon="mdi-magnify"
          class="rs-search-input"
        />
        <v-spacer />
        <span class="rs-count">{{ $t('共') }} <b>{{ filteredMetrics.length }}</b> {{ $t('个度量值') }}</span>
      </div>
    </div>

    <v-card class="rs-list-card">
      <v-card-title class="rs-table-toolbar">
        <span>{{ $t('度量值列表') }}</span>
        <div class="d-flex align-center ga-2 flex-wrap">
          <span v-if="valuesAt" class="text-caption rs-muted">{{ $t('计算于') }} {{ valuesAt }}</span>
          <v-btn
            size="small"
            variant="text"
            prepend-icon="mdi-calculator-variant-outline"
            :loading="valuesLoading"
            @click="loadValues"
          > {{ $t('刷新数值') }} </v-btn>
          <v-btn size="small" color="primary" variant="flat" prepend-icon="mdi-plus" @click="openNew">{{ $t('新增度量值') }}</v-btn>
        </div>
      </v-card-title>
      <v-card-text>
        <v-progress-linear v-if="loading" indeterminate color="primary" rounded />
        <v-alert v-else-if="error" type="error" variant="tonal" class="ma-4">{{ error }}</v-alert>
        <div v-else-if="!filteredMetrics.length" class="rs-empty">
          <div class="rs-empty-icon">
            <v-icon icon="mdi-chart-box-plus-outline" size="30" />
          </div>
          <div class="rs-empty-title">{{ keyword || projectFilter !== '全部项目' || typeFilter !== 'all' ? $t('没有匹配的度量值') : $t('还没有度量值') }}</div>
          <div class="rs-empty-text">{{ $t('从数据源中选择聚合方式，或使用派生表达式与 SQL 构建更复杂的指标。') }}</div>
          <v-btn class="mt-4" color="primary" prepend-icon="mdi-plus" @click="openNew">{{ $t('新增度量值') }}</v-btn>
        </div>
        <v-table v-else class="metrics-table">
          <thead>
            <tr>
              <th style="width: 320px">{{ $t('名称') }}</th>
              <th style="width: 150px">ID</th>
              <th style="width: 120px">{{ $t('项目') }}</th>
              <th style="width: 100px">{{ $t('类型') }}</th>
              <th style="width: 170px; min-width: 170px; max-width: 170px">
                <div class="d-flex align-center ga-2">
                  <span>{{ $t('当前值') }}</span>
                  <v-progress-circular v-if="valuesLoading" size="12" width="2" indeterminate color="primary" />
                </div>
              </th>
              <th style="width: 150px">{{ $t('分组 / 格式') }}</th>
              <th style="width: 210px">{{ $t('操作') }}</th>
            </tr>
          </thead>
          <tbody>
            <tr v-for="m in filteredMetrics" :key="m.id">
              <td>
                <div class="rs-name-cell">
                  <div class="rs-file-icon" :class="metricIconClass(m)">
                    <v-icon :icon="metricIcon(m)" size="18" />
                  </div>
                  <div style="min-width: 0">
                    <div class="name" :title="m.name">{{ m.name }}</div>
                    <div class="sub" :title="m.description || ''">{{ m.description || $t('暂无说明') }}</div>
                  </div>
                </div>
              </td>
              <td><span class="rs-code">{{ m.id }}</span></td>
              <td>
                <v-chip size="x-small" variant="tonal" color="primary">{{ m.project || '默认项目' }}</v-chip>
              </td>
              <td>
                <v-chip size="small" variant="tonal" :color="metricTypeColor(m)">{{ metricType(m) }}</v-chip>
              </td>
              <td class="metric-value-cell">
                <template v-if="metricValues[m.id]">
                  <v-tooltip v-if="metricValues[m.id].error" :text="metricValues[m.id].error!" location="top">
                    <template #activator="{ props }">
                      <v-chip v-bind="props" size="small" variant="tonal" color="error" prepend-icon="mdi-alert-circle-outline"> {{ $t('计算失败') }} </v-chip>
                    </template>
                  </v-tooltip>
                  <div
                    v-else-if="metricValues[m.id].isSeries"
                    class="metric-current metric-current-series"
                    :title="metricValueFull(metricValues[m.id])"
                  >
                    <v-icon icon="mdi-chart-bar" size="15" color="primary" />
                    <span class="metric-current-value">{{ metricValueShort(metricValues[m.id]) }}</span>
                  </div>
                  <div v-else class="metric-current" :title="metricValueFull(metricValues[m.id])">
                    <span class="metric-current-value">{{ metricValueShort(metricValues[m.id]) }}</span>
                  </div>
                </template>
                <span v-else-if="valuesLoading" class="text-caption rs-muted">{{ $t('计算中…') }}</span>
                <span v-else class="text-caption rs-muted">{{ $t('暂无') }}</span>
              </td>
              <td class="text-medium-emphasis">
                {{ m.groupBy || $t('暂无') }}
                <span v-if="m.format" class="d-block text-caption">{{ m.format }}</span>
                <span v-if="m.unit" class="d-block text-caption">{{ $t('单位：{unit}', { unit: m.unit }) }}</span>
              </td>
              <td>
                <div class="rs-row-actions">
                  <v-btn size="small" variant="text" prepend-icon="mdi-eye-outline" @click="previewMetric(m)">{{ $t('预览') }}</v-btn>
                  <v-btn size="small" variant="text" prepend-icon="mdi-pencil-outline" @click="openEdit(m)">{{ $t('编辑') }}</v-btn>
                  <v-menu location="bottom end" offset="4">
                    <template #activator="{ props }">
                      <v-btn v-bind="props" size="small" variant="text" icon="mdi-dots-horizontal" :title="$t('更多操作')" :aria-label="$t('更多操作')" />
                    </template>
                    <v-list density="compact" min-width="170">
                      <v-list-item prepend-icon="mdi-folder-outline" :title="$t('移动到文件夹')" @click="askFolder(m)" />
                      <v-list-item prepend-icon="mdi-tag-outline" :title="$t('复制引用标签')" @click="copyTag(m)" />
                      <v-divider class="my-1" />
                      <v-list-item prepend-icon="mdi-delete-outline" :title="$t('删除')" base-color="error" @click="remove(m)" />
                    </v-list>
                  </v-menu>
                </div>
              </td>
            </tr>
          </tbody>
        </v-table>
      </v-card-text>
    </v-card>

    <v-dialog v-model="modalOpen" max-width="1080" persistent scrollable>
      <v-card>
        <v-card-title>
          <div class="dialog-title-row">
            <div>
              {{ editing ? $t('编辑度量值') : $t('新增度量值') }}
              <div class="dialog-subtitle">{{ $t('选择一种类型，配置计算规则并在线试算。') }}</div>
            </div>
            <v-btn variant="text" icon="mdi-close" size="small" @click="closeModal" />
          </div>
        </v-card-title>
        <v-card-text>
          <v-btn-toggle v-model="mode" mandatory divided density="compact" class="mb-4">
            <v-btn value="base" prepend-icon="mdi-sigma">{{ $t('基础') }}</v-btn>
            <v-btn value="derived" prepend-icon="mdi-function-variant">{{ $t('派生') }}</v-btn>
            <v-btn value="sql" prepend-icon="mdi-console">SQL</v-btn>
          </v-btn-toggle>

          <div class="rs-form-grid">
            <v-text-field v-model="form.name" :label="$t('名称')" class="mb-2" />
            <v-text-field
              v-model="form.id"
              :label="$t('ID（字母数字_-）')"
              :disabled="editing"
              placeholder="m_xxx"
              class="mb-2"
            />
            <v-select v-model="form.project" :items="projectChoices" :label="$t('所属项目')" density="compact" variant="outlined" hide-details class="mb-2" />
            <v-text-field v-model="form.format" :label="$t('输出格式（可选）')" placeholder="#,##0.00 / 0.00%" class="mb-2" />
            <v-text-field v-model="form.unit" :label="$t('单位（可选）')" placeholder="台 / 项" maxlength="30" class="mb-2" />
          </div>

          <template v-if="mode === 'base'">
            <div class="rs-form-grid">
              <v-select
                v-model="form.sourceId"
                :items="datasources"
                item-title="name"
                item-value="id"
                :label="$t('数据源')"
                class="mb-2"
              />
              <v-select
                v-model="form.agg"
                :items="aggItems"
                item-title="title"
                item-value="value"
                :label="$t('聚合方式')"
                class="mb-2"
              />
              <v-combobox
                v-model="form.field"
                :items="sourceColumns"
                :label="$t('字段（计数可留空表示行数）')"
                class="mb-2"
                :loading="columnsLoading"
                :hint="$t('可从数据源列中选择或手动输入')"
                persistent-hint
                clearable
              />
              <v-combobox
                v-model="form.groupBy"
                :items="sourceColumns"
                :label="$t('分组字段（可选）')"
                class="mb-2"
                :loading="columnsLoading"
                clearable
              />
            </div>

            <div class="rs-form-section">
              <div class="rs-form-section-title">{{ $t('条件筛选（可选）') }}</div>
              <div v-for="(flt, idx) in form.filters" :key="idx" class="d-flex ga-2 mb-2 align-center flex-wrap">
                <v-combobox
                  v-model="flt.field"
                  :items="sourceColumns"
                  :label="$t('字段')"
                  variant="outlined"
                  density="compact"
                  hide-details
                  style="max-width: 190px"
                  :loading="columnsLoading"
                />
                <v-select
                  v-model="flt.operator"
                  :items="['=', '!=', '>', '>=', '<', '<=', 'contains', 'notcontains', 'startswith', 'isnull', 'notnull', 'in', 'notin']"
                  :label="$t('操作符')"
                  variant="outlined"
                  density="compact"
                  hide-details
                  style="max-width: 150px"
                />
                <v-text-field
                  v-model="flt.value"
                  :label="$t('值')"
                  variant="outlined"
                  density="compact"
                  hide-details
                  style="max-width: 190px"
                  :disabled="flt.operator === 'isnull' || flt.operator === 'notnull'"
                />
                <v-btn size="small" variant="text" color="error" icon="mdi-delete-outline" @click="form.filters.splice(idx, 1)" />
              </div>
              <v-btn
                size="small"
                variant="outlined"
                prepend-icon="mdi-plus"
                @click="form.filters.push({ field: '', operator: '=', value: '' })"
              > {{ $t('添加条件') }} </v-btn>
            </div>
          </template>

          <template v-if="mode === 'derived'">
            <v-textarea
              v-model="form.expression"
              :label="$t('表达式（可用 [度量ID] 引用）')"
              variant="outlined"
              rows="3"
              class="mb-3"
              :placeholder="$t('例如 [m_a] / [m_b]')"
            />
            <div class="rs-form-section">
              <div class="rs-form-section-title">{{ $t('快捷插入') }}</div>
              <div class="d-flex flex-wrap ga-1 mb-3 align-center">
                <v-btn v-for="op in ['+', '-', '*', '/', '(', ')']" :key="op" size="x-small" variant="outlined" @click="insertExpr(op)">
                  {{ op }}
                </v-btn>
                <v-text-field
                  v-model="constValue"
                  density="compact"
                  variant="outlined"
                  hide-details
                  style="max-width: 120px"
                  :placeholder="$t('常数')"
                />
                <v-btn size="x-small" variant="outlined" @click="insertConst">{{ $t('插入常数') }}</v-btn>
              </div>
              <div class="d-flex flex-wrap align-center ga-2">
                <span class="text-caption rs-muted">{{ $t('插入度量：') }}</span>
                <v-chip
                  v-for="m in refMetrics"
                  :key="m.id"
                  size="small"
                  variant="tonal"
                  color="primary"
                  class="cursor-pointer"
                  :title="$t('插入 [{id}]', { id: m.id })"
                  @click="insertRef(m.id)"
                >
                  {{ m.name }}
                  <span class="text-caption ml-1" style="opacity: 0.65">（{{ m.id }}）</span>
                </v-chip>
                <span v-if="!refMetrics.length" class="text-caption rs-muted">{{ $t('（暂无可引用的基础/序列度量）') }}</span>
              </div>
            </div>
          </template>

          <template v-if="mode === 'sql'">
            <div class="rs-form-section">
              <div class="rs-form-section-title">{{ $t('选择数据源（SQL 中用数据源 ID 引用）') }}</div>
              <div class="d-flex flex-wrap ga-4">
                <v-checkbox
                  v-for="d in datasources"
                  :key="d.id"
                  v-model="form.sourceIds"
                  :label="d.name"
                  :value="d.id"
                  density="compact"
                  hide-details
                />
              </div>
            </div>

            <div class="rs-form-section">
              <div class="rs-form-section-title">{{ $t('字段参考') }}</div>
              <v-select
                v-model="refTableId"
                :items="datasources"
                :item-title="(d: any) => `${d.name} (${d.id})`"
                item-value="id"
                :label="$t('选择数据源 / 表')"
                variant="outlined"
                density="compact"
                clearable
                hide-details
                @update:model-value="loadRefTableColumns"
              />
              <div v-if="refTableLoading" class="text-caption rs-muted mt-2">{{ $t('正在加载字段…') }}</div>
              <div v-else-if="refTableColumns.length" class="mt-2">
                <div class="text-caption rs-muted mb-2">{{ $t('点击字段即可复制：') }}</div>
                <div class="d-flex flex-wrap ga-1">
                  <v-chip
                    v-for="col in refTableColumns"
                    :key="col"
                    size="small"
                    variant="tonal"
                    color="primary"
                    class="cursor-pointer"
                    @click="copyCol(col)"
                  >
                    {{ col }}
                  </v-chip>
                </div>
              </div>
            </div>

            <ParamPicker class="mb-2" :parameters="allParameters" :project="form.project" @insert="(token) => (form.sql = (form.sql || '') + token)" />
            <v-textarea
              v-model="form.sql"
              label="SQL"
              variant="outlined"
              rows="5"
              class="mb-2"
              placeholder='SELECT COUNT(*) FROM "ds_xxx"'
              :hint="$t('返回一列为标量，两列为序列；支持模板参数标签')"
              persistent-hint
            />
          </template>

          <div class="d-flex align-center ga-2 mt-4">
            <v-btn color="primary" variant="tonal" prepend-icon="mdi-play-outline" :loading="testing" @click="runTest"> {{ $t('试算') }} </v-btn>
            <span class="text-caption rs-muted">{{ $t('试算不会保存当前配置。') }}</span>
          </div>

          <div v-if="testResultRaw !== null && testResultRaw !== undefined" class="mt-4">
            <div class="rs-section-title">{{ $t('试算结果') }}</div>
            <v-alert v-if="testResultRaw && testResultRaw.__error" type="error" variant="tonal">
              {{ testResultRaw.__error }}
            </v-alert>
            <template v-else-if="testResultRaw.isSeries && testResultRaw.series">
              <div class="d-flex align-center justify-space-between flex-wrap ga-2 mb-2">
                <span class="rs-count">{{ $t('共') }} <b>{{ (testResultRaw.series.categories || []).length }}</b> {{ $t('个分类') }}</span>
                <v-btn size="small" variant="outlined" @click="showChart = !showChart">
                  {{ showChart ? $t('隐藏图表') : $t('查看柱状图') }}
                </v-btn>
              </div>
              <v-table density="compact">
                <thead>
                  <tr>
                    <th>{{ $t('分类') }}</th>
                    <th>{{ $t('值') }}</th>
                  </tr>
                </thead>
                <tbody>
                  <tr v-for="(cat, i) in testResultRaw.series.categories || []" :key="i">
                    <td>{{ cat }}</td>
                    <td class="font-weight-medium">{{ (testResultRaw.series.values || [])[i] }}</td>
                  </tr>
                </tbody>
              </v-table>
              <div v-if="showChart" class="rs-inline-chart">
                <div
                  v-for="(cat, i) in (testResultRaw.series.categories || []).slice(0, 20)"
                  :key="i"
                  class="rs-inline-bar-row"
                >
                  <span class="rs-inline-bar-label" :title="cat">{{ cat }}</span>
                  <div class="rs-inline-bar-track">
                    <i :style="{ width: barPercent((testResultRaw.series.values || [])[i], testResultRaw.series.values) }" />
                  </div>
                  <span class="rs-inline-bar-value">{{ (testResultRaw.series.values || [])[i] }}</span>
                </div>
                <div v-if="(testResultRaw.series.categories || []).length > 20" class="text-caption rs-muted mt-1"> {{ $t('仅显示前 20 条') }} </div>
              </div>
            </template>
            <template v-else>
              <v-card variant="outlined" style="max-width: 420px">
                <v-card-text class="d-flex align-center justify-space-between">
                  <span class="rs-muted">{{ $t('计算结果') }}</span>
                  <span class="text-h6 font-weight-bold" style="color: var(--rs-primary)">
                    {{ testResultRaw.display ?? testResultRaw.value ?? testResultRaw }}
                  </span>
                </v-card-text>
              </v-card>
            </template>
          </div>

          <v-text-field v-model="form.description" :label="$t('说明（可选）')" class="mt-4" />
          <v-alert v-if="modalError" type="error" variant="tonal" class="mt-3">{{ modalError }}</v-alert>
        </v-card-text>
        <v-card-actions>
          <v-spacer />
          <v-btn variant="text" @click="closeModal">{{ $t('取消') }}</v-btn>
          <v-btn color="primary" :loading="saving" prepend-icon="mdi-content-save-outline" @click="save">{{ $t('保存') }}</v-btn>
        </v-card-actions>
      </v-card>
    </v-dialog>

    <v-dialog v-model="previewOpen" max-width="780">
      <v-card>
        <v-card-title>
          <div class="dialog-title-row">
            <div> {{ $t('度量值预览') }} <div class="dialog-subtitle">{{ previewMetricName }}</div>
            </div>
            <v-btn variant="text" icon="mdi-close" size="small" @click="previewOpen = false" />
          </div>
        </v-card-title>
        <v-card-text>
          <v-progress-linear v-if="previewLoading" indeterminate color="primary" class="mb-4" />
          <v-alert v-if="previewResultRaw && previewResultRaw.__error" type="error" variant="tonal">
            {{ previewResultRaw.__error }}
          </v-alert>
          <template v-else-if="previewResultRaw !== null && previewResultRaw !== undefined">
            <template v-if="previewResultRaw.isSeries && previewResultRaw.series">
              <div class="d-flex align-center justify-space-between flex-wrap ga-2 mb-2">
                <span class="rs-count">{{ $t('共') }} <b>{{ (previewResultRaw.series.categories || []).length }}</b> {{ $t('个分类') }}</span>
                <v-btn size="small" variant="outlined" @click="previewShowChart = !previewShowChart">
                  {{ previewShowChart ? $t('隐藏图表') : $t('查看柱状图') }}
                </v-btn>
              </div>
              <v-table density="compact">
                <thead>
                  <tr>
                    <th>{{ $t('分类') }}</th>
                    <th>{{ $t('值') }}</th>
                  </tr>
                </thead>
                <tbody>
                  <tr v-for="(cat, i) in previewResultRaw.series.categories || []" :key="i">
                    <td>{{ cat }}</td>
                    <td class="font-weight-medium">{{ (previewResultRaw.series.values || [])[i] }}</td>
                  </tr>
                </tbody>
              </v-table>
              <div v-if="previewShowChart" class="rs-inline-chart">
                <div
                  v-for="(cat, i) in (previewResultRaw.series.categories || []).slice(0, 20)"
                  :key="i"
                  class="rs-inline-bar-row"
                >
                  <span class="rs-inline-bar-label" :title="cat">{{ cat }}</span>
                  <div class="rs-inline-bar-track">
                    <i :style="{ width: barPercent((previewResultRaw.series.values || [])[i], previewResultRaw.series.values) }" />
                  </div>
                  <span class="rs-inline-bar-value">{{ (previewResultRaw.series.values || [])[i] }}</span>
                </div>
              </div>
            </template>
            <template v-else>
              <v-card variant="outlined" style="max-width: 420px">
                <v-card-text class="d-flex align-center justify-space-between">
                  <span class="rs-muted">{{ $t('计算结果') }}</span>
                  <span class="text-h6 font-weight-bold" style="color: var(--rs-primary)">
                    {{ previewResultRaw.display ?? previewResultRaw.value ?? previewResultRaw }}
                  </span>
                </v-card-text>
              </v-card>
            </template>
          </template>
        </v-card-text>
        <v-card-actions>
          <v-spacer />
          <v-btn variant="text" @click="previewOpen = false">{{ $t('关闭') }}</v-btn>
        </v-card-actions>
      </v-card>
    </v-dialog>

    <FolderMoveDialog
      v-model="folderDialog"
      kind="metric"
      :item="folderTarget"
      :folders="folderOptions"
      @moved="load"
    />
  </div>
</template>

<script setup lang="ts">
import { computed, onMounted, ref, watch } from 'vue'
import { useRouter } from 'vue-router'
import { apiFetch } from '../lib/api'
import { locale, t } from '../i18n'
import { metricDisplayText } from '../lib/format'
import { ALL_PROJECTS, projectFilterTitle, useProjectFilter } from '../lib/projectFilter'
import { foldersFor, inFolder, loadFolders, useFolderFilter } from '../lib/folders'
import FolderMoveDialog from '../components/FolderMoveDialog.vue'
import ParamPicker from '../components/ParamPicker.vue'

const loading = ref(true)
const error = ref('')
const metrics = ref<any[]>([])
const allParameters = ref<any[]>([])
const datasources = ref<any[]>([])
const { projectFilter, projectOptions, projectChoices, setProjectNames, onProjectChange } = useProjectFilter()
const { folderFilter } = useFolderFilter()
const router = useRouter()

function openSnapshots() {
  const query: Record<string, string> = { save: '1' }
  if (projectFilter.value !== ALL_PROJECTS) query.project = projectFilter.value
  void router.push({ path: '/metric-snapshots', query })
}

const folderDialog = ref(false)
const folderTarget = ref<any>(null)
const folderOptions = computed(() => foldersFor('metric', projectFilter.value))

function askFolder(item: any) {
  folderTarget.value = item
  folderDialog.value = true
}
const typeFilter = ref('all')
const keyword = ref('')

type MetricValue = {
  id: string
  display: string
  unit?: string | null
  value?: any
  isSeries: boolean
  seriesCount: number
  error?: string | null
}

const metricValues = ref<Record<string, MetricValue>>({})
const valuesLoading = ref(false)
const valuesAt = ref('')
let valuesRequest = 0

async function loadValues() {
  const request = ++valuesRequest
  valuesLoading.value = true
  try {
    const res = await apiFetch<{ items: MetricValue[]; evaluatedAt: string }>('/api/metrics/values')
    if (request !== valuesRequest) return
    const next: Record<string, MetricValue> = {}
    for (const item of res?.items || []) next[item.id] = item
    metricValues.value = next
    const at = res?.evaluatedAt ? new Date(res.evaluatedAt) : null
    valuesAt.value = at && !Number.isNaN(at.getTime())
      ? at.toLocaleTimeString(locale.value, { hour12: false })
      : ''
  } catch {
    if (request !== valuesRequest) return
    metricValues.value = {}
    valuesAt.value = ''
  } finally {
    if (request === valuesRequest) valuesLoading.value = false
  }
}

const typeOptions = computed(() => [
  { title: t('全部类型'), value: 'all' },
  { title: t('基础'), value: 'base' },
  { title: t('派生'), value: 'derived' },
  { title: 'SQL', value: 'sql' },
  { title: t('序列'), value: 'series' },
])

function metricKind(m: any) {
  if (m.expression) return 'derived'
  if (m.sql) return 'sql'
  if (m.groupBy) return 'series'
  return 'base'
}

function metricType(m: any) {
  return metricKind(m) === 'derived'
    ? t('派生')
    : metricKind(m) === 'sql'
      ? 'SQL'
      : metricKind(m) === 'series'
        ? t('序列')
        : t('基础')
}

function metricTypeColor(m: any) {
  return metricKind(m) === 'derived'
    ? 'purple'
    : metricKind(m) === 'sql'
      ? 'blue'
      : metricKind(m) === 'series'
        ? 'orange'
        : 'teal'
}

function metricIcon(m: any) {
  return metricKind(m) === 'derived'
    ? 'mdi-function-variant'
    : metricKind(m) === 'sql'
      ? 'mdi-console'
      : metricKind(m) === 'series'
        ? 'mdi-chart-bar'
        : 'mdi-sigma'
}

function metricIconClass(m: any) {
  return metricKind(m) === 'derived'
    ? 'purple'
    : metricKind(m) === 'sql'
      ? 'blue'
      : metricKind(m) === 'series'
        ? 'orange'
        : ''
}

function metricValueFull(item: MetricValue): string {
  if (item.isSeries) return metricDisplayText(item.display, item.seriesCount)
  const text = item.display || (item.value === null || item.value === undefined ? t('暂无') : String(item.value))
  return item.unit ? `${text} ${item.unit}` : text
}

function metricValueShort(item: MetricValue): string {
  const chars = Array.from(metricValueFull(item))
  return chars.length > 10 ? `${chars.slice(0, 10).join('')}…` : chars.join('')
}

const modalOpen = ref(false)
const editing = ref(false)
const editingVersion = ref(0)
const saving = ref(false)
const modalError = ref('')
const mode = ref<'base' | 'derived' | 'sql'>('base')
const testing = ref(false)
const testResultRaw = ref<any>(null)
const sourceColumns = ref<string[]>([])
const columnsLoading = ref(false)
const refTableId = ref('')
const refTableColumns = ref<string[]>([])
const refTableLoading = ref(false)
const constValue = ref('')
const showChart = ref(false)

const previewOpen = ref(false)
const previewLoading = ref(false)
const previewMetricName = ref('')
const previewResultRaw = ref<any>(null)
const previewShowChart = ref(false)

const aggItems = computed(() => [
  { title: t('求和'), value: 'sum' },
  { title: t('计数'), value: 'count' },
  { title: t('去重计数'), value: 'countDistinct' },
  { title: t('平均值'), value: 'avg' },
  { title: t('最小值'), value: 'min' },
  { title: t('最大值'), value: 'max' },
  { title: t('串接'), value: 'concat' },
  { title: t('去重串接'), value: 'concatDistinct' },
  { title: t('首条'), value: 'first' },
  { title: t('末条'), value: 'last' },
])

const form = ref<any>({
  id: '',
  name: '',
  project: '默认项目',
  sourceId: '',
  agg: 'sum',
  field: '',
  groupBy: '',
  format: '',
  unit: '',
  description: '',
  expression: '',
  sql: '',
  sourceIds: [] as string[],
  filters: [] as any[],
})

const refMetrics = computed(() => metrics.value.filter((m: any) => !m.expression && !m.sql))


const filteredMetrics = computed(() => {
  let items = metrics.value
  if (projectFilter.value !== '全部项目') {
    items = items.filter((m) => (m.project || '默认项目') === projectFilter.value)
  }
  if (folderFilter.value && folderFilter.value !== '全部分组') {
    items = items.filter((m) => inFolder(m, folderFilter.value))
  }
  if (typeFilter.value !== 'all') {
    items = items.filter((m) => metricKind(m) === typeFilter.value)
  }
  const query = keyword.value.trim().toLowerCase()
  if (query) {
    items = items.filter((m) =>
      [m.name, m.id, m.description, m.project].some((value) =>
        String(value || '').toLowerCase().includes(query),
      ),
    )
  }
  return items
})

watch(
  () => form.value.sourceId,
  (newId) => {
    if (modalOpen.value && mode.value === 'base') {
      loadSourceColumns(newId || '')
    }
  },
)

watch(
  () => mode.value,
  (m) => {
    if (modalOpen.value && m === 'base' && form.value.sourceId) {
      loadSourceColumns(form.value.sourceId)
    }
  },
)

async function load() {
  loading.value = true
  error.value = ''
  try {
    const s = await apiFetch<any>('/api/state')
    metrics.value = s.metrics || []
    datasources.value = s.datasources || []
    allParameters.value = s.parameters || []
    setProjectNames([
      ...(s.projects || []).map((project: any) => project?.name ?? project),
      ...(s.metrics || []).map((metric: any) => metric.project || '默认项目'),
    ])
  } catch (e: any) {
    error.value = e?.message || t('加载失败')
  } finally {
    loading.value = false
  }
  void loadValues()
  void loadFolders()
}

async function loadSourceColumns(sourceId: string) {
  sourceColumns.value = []
  if (!sourceId) return
  columnsLoading.value = true
  try {
    const preview = await apiFetch<any>(`/api/datasources/${encodeURIComponent(sourceId)}/preview?limit=1`, {
      method: 'POST',
    })
    const cols = (preview?.columns || []).map((c: any) => (typeof c === 'string' ? c : c.name)).filter(Boolean)
    sourceColumns.value = cols
  } catch {
    sourceColumns.value = []
  } finally {
    columnsLoading.value = false
  }
}

async function loadRefTableColumns(sourceId: string) {
  refTableColumns.value = []
  if (!sourceId) return
  refTableLoading.value = true
  try {
    const preview = await apiFetch<any>(`/api/datasources/${encodeURIComponent(sourceId)}/preview?limit=1`, {
      method: 'POST',
    })
    const cols = (preview?.columns || []).map((c: any) => (typeof c === 'string' ? c : c.name)).filter(Boolean)
    refTableColumns.value = cols
  } catch {
    refTableColumns.value = []
  } finally {
    refTableLoading.value = false
  }
}

function openNew() {
  editing.value = false
  editingVersion.value = 0
  modalError.value = ''
  testResultRaw.value = null
  mode.value = 'base'
  sourceColumns.value = []
  refTableId.value = ''
  refTableColumns.value = []
  const defaultProject = projectFilter.value !== '全部项目' ? projectFilter.value : '默认项目'
  form.value = {
    id: '',
    name: '',
    project: defaultProject,
    sourceId: datasources.value[0]?.id || '',
    agg: 'sum',
    field: '',
    groupBy: '',
    format: '',
    unit: '',
    description: '',
    expression: '',
    sql: '',
    sourceIds: [],
    filters: [],
  }
  modalOpen.value = true
  if (form.value.sourceId) loadSourceColumns(form.value.sourceId)
}

function openEdit(m: any) {
  editing.value = true
  editingVersion.value = Number(m.version) || 0
  modalError.value = ''
  testResultRaw.value = null
  showChart.value = false
  sourceColumns.value = []
  refTableId.value = ''
  refTableColumns.value = []
  constValue.value = ''
  if (m.sql) mode.value = 'sql'
  else if (m.expression) mode.value = 'derived'
  else mode.value = 'base'
  form.value = {
    id: m.id,
    name: m.name,
    project: m.project || '默认项目',
    sourceId: m.sourceId || '',
    agg: m.agg || 'sum',
    field: m.field || '',
    groupBy: m.groupBy || '',
    format: m.format || '',
    unit: m.unit || '',
    description: m.description || '',
    expression: m.expression || '',
    sql: m.sql || '',
    sourceIds: Array.isArray(m.sourceIds) ? [...m.sourceIds] : m.sourceId ? [m.sourceId] : [],
    filters: Array.isArray(m.filters) ? JSON.parse(JSON.stringify(m.filters)) : [],
  }
  modalOpen.value = true
  if (form.value.sourceId && mode.value === 'base') loadSourceColumns(form.value.sourceId)
}

function closeModal() {
  modalOpen.value = false
}

function insertRef(id: string) {
  const cur = form.value.expression || ''
  form.value.expression = cur ? cur + ' [' + id + ']' : '[' + id + ']'
}

function insertExpr(s: string) {
  const cur = form.value.expression || ''
  form.value.expression = cur ? cur + ' ' + s : s
}

function insertConst() {
  const v = (constValue.value || '').trim()
  if (!v) return
  insertExpr(v)
  constValue.value = ''
}

function copyCol(col: string) {
  try {
    navigator.clipboard?.writeText('"' + col + '"')
  } catch {
    /* ignore */
  }
}

function barPercent(value: any, values: any[]) {
  const numbers = (values || []).map((v) => Number(v) || 0)
  const max = Math.max(...numbers, 1)
  return Math.max(2, Math.round(((Number(value) || 0) / max) * 100)) + '%'
}

async function runTest() {
  testResultRaw.value = null
  showChart.value = false
  testing.value = true
  try {
    const payload = buildPayload()
    const res = await apiFetch('/api/metrics/test', {
      method: 'POST',
      body: JSON.stringify({ metric: payload, params: {} }),
    })
    testResultRaw.value = res
  } catch (e: any) {
    testResultRaw.value = { __error: t('试算失败: {message}', { message: e?.message || t('未知错误') }) }
  } finally {
    testing.value = false
  }
}

function buildPayload(): any {
  const base: any = {
    id: editing.value ? form.value.id : form.value.id.trim(),
    version: editingVersion.value,
    name: form.value.name.trim(),
    project: (form.value.project || '默认项目').trim(),
    description: form.value.description?.trim() || '',
    format: form.value.format?.trim() || null,
    unit: form.value.unit?.trim() || null,
    filters: (form.value.filters || [])
      .filter((f: any) => f && f.field)
      .map((f: any) => ({ field: f.field, operator: f.operator || '=', value: f.value || '' })),
  }
  if (mode.value === 'base') {
    return {
      ...base,
      sourceId: form.value.sourceId,
      agg: form.value.agg,
      field: form.value.field?.trim() || null,
      groupBy: form.value.groupBy?.trim() || null,
      expression: null,
      sql: null,
      sourceIds: [],
    }
  }
  if (mode.value === 'derived') {
    return {
      ...base,
      expression: form.value.expression?.trim() || null,
      sql: null,
      sourceId: null,
      agg: null,
      field: null,
      groupBy: null,
      sourceIds: [],
    }
  }
  return {
    ...base,
    sql: form.value.sql?.trim() || null,
    sourceIds: form.value.sourceIds || [],
    sourceId: (form.value.sourceIds && form.value.sourceIds[0]) || null,
    expression: null,
    agg: null,
    field: null,
    groupBy: null,
  }
}

async function save() {
  modalError.value = ''
  if (!form.value.name?.trim()) {
    modalError.value = t('请填写名称')
    return
  }
  if (!editing.value) {
    if (!form.value.id?.trim()) {
      modalError.value = t('请填写 ID')
      return
    }
    if (!/^[A-Za-z0-9_-]{1,64}$/.test(form.value.id.trim())) {
      modalError.value = t('ID 只能包含字母、数字、下划线和短横线')
      return
    }
  }
  if (mode.value === 'base' && !form.value.sourceId) {
    modalError.value = t('请选择数据源')
    return
  }
  if (mode.value === 'derived' && !form.value.expression?.trim()) {
    modalError.value = t('请填写表达式')
    return
  }
  if (mode.value === 'sql') {
    if (!form.value.sql?.trim()) {
      modalError.value = t('请填写 SQL')
      return
    }
    if (!form.value.sourceIds || form.value.sourceIds.length === 0) {
      modalError.value = t('请至少勾选一个数据源')
      return
    }
  }
  saving.value = true
  try {
    const payload = buildPayload()
    await apiFetch('/api/metrics', { method: 'POST', body: JSON.stringify(payload) })
    modalOpen.value = false
    await load()
  } catch (e: any) {
    modalError.value = e?.message || t('保存失败')
  } finally {
    saving.value = false
  }
}

function copyTag(m: any) {
  const tag = `{{m:${m.id}}}`
  navigator.clipboard
    ?.writeText(tag)
    .then(() => alert(t('已复制：{tag}', { tag })))
    .catch(() => alert(t('复制失败：{tag}', { tag })))
}

async function previewMetric(m: any) {
  previewMetricName.value = m.name || m.id
  previewOpen.value = true
  previewLoading.value = true
  previewResultRaw.value = null
  previewShowChart.value = false
  try {
    const res = await apiFetch('/api/metrics/test', {
      method: 'POST',
      body: JSON.stringify({ metric: m, params: {} }),
    })
    previewResultRaw.value = res
  } catch (e: any) {
    previewResultRaw.value = { __error: e?.message || t('预览失败') }
  } finally {
    previewLoading.value = false
  }
}

async function remove(m: any) {
  if (!confirm(t('删除度量值「{name}」？', { name: m.name }))) return
  try {
    await apiFetch(`/api/metrics/${encodeURIComponent(m.id)}`, { method: 'DELETE' })
    await load()
  } catch (e: any) {
    alert(e?.message || t('删除失败'))
  }
}

onMounted(load)
</script>
