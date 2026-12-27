<template>
  <div class="rs-page">
    <div class="rs-page-header">
      <div>
        <h1 class="rs-page-title">{{ $t('参数') }}</h1>
        <p class="rs-page-subtitle"> {{ $t('项目级参数：数据源 / 度量值 / 表格的 SQL 用') }} <code v-pre>{{p:参数名}}</code> {{ $t('引用，报告设计器输入卡片按类型选择控件。') }} </p>
      </div>
      <div class="rs-page-actions">
        <v-btn v-if="auth.canManageTenant" variant="outlined" prepend-icon="mdi-calendar-range" @click="openCycleSettings">{{ $t('周期设置') }}</v-btn>
        <v-btn variant="outlined" prepend-icon="mdi-refresh" :loading="loading" @click="load">{{ $t('刷新') }}</v-btn>
        <v-btn color="primary" prepend-icon="mdi-plus" @click="openNew">{{ $t('新增参数') }}</v-btn>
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
        <v-spacer />
        <span class="rs-count">{{ $t('共') }} <b>{{ filtered.length }}</b> {{ $t('个参数') }}</span>
      </div>
    </div>

    <v-alert v-if="error" type="error" variant="tonal" class="mb-4">{{ error }}</v-alert>

    <v-table v-if="!loading && filtered.length" density="compact">
      <thead>
        <tr><th>{{ $t('参数名') }}</th><th>{{ $t('项目') }}</th><th>{{ $t('类型') }}</th><th>{{ $t('默认值') }}</th><th>{{ $t('选项') }}</th><th>{{ $t('说明') }}</th><th /></tr>
      </thead>
      <tbody>
        <tr v-for="parameter in filtered" :key="parameter.id">
          <td><code v-pre>{{p:</code>{{ parameter.name }}<code v-pre>}}</code></td>
          <td>{{ parameter.project }}</td>
          <td>{{ typeLabel(parameter.type) }}</td>
          <td>{{ defaultLabel(parameter) }}</td>
          <td>
            <template v-if="parameter.optionsSource === 'datasource'">
              <v-chip size="x-small" variant="tonal" color="primary">{{ $t('来自') }} {{ sourceLabel(parameter) }}</v-chip>
            </template>
            <template v-else>{{ optionsLabel(parameter) }}</template>
          </td>
          <td>{{ parameter.description || $t('暂无') }}<v-chip v-if="parameter.optional" size="x-small" variant="tonal" class="ml-2">{{ $t('可选') }}</v-chip></td>
          <td class="text-right">
            <v-btn size="x-small" variant="text" @click="openEdit(parameter)">{{ $t('编辑') }}</v-btn>
            <v-btn size="x-small" variant="text" color="error" @click="remove(parameter)">{{ $t('删除') }}</v-btn>
          </td>
        </tr>
      </tbody>
    </v-table>
    <div v-else-if="!loading && !error" class="rs-empty">
      <div class="rs-empty-title">{{ $t('还没有参数') }}</div>
      <div class="rs-empty-text">{{ $t('先在这个项目里新增一个参数，再在数据源 SQL 里用下拉框插入它。') }}</div>
    </div>

    <v-dialog v-model="dialogOpen" max-width="560">
      <v-card>
        <v-card-title>{{ form.id ? $t('编辑参数') : $t('新增参数') }}</v-card-title>
        <v-card-text>
          <v-select
            v-model="form.project"
            :items="projectNames"
            :label="$t('所属项目')"
            density="compact"
            variant="outlined"
            hide-details
            class="mb-2"
          />
          <v-text-field v-model="form.name" :label="$t('参数名（SQL 里的 {{p:名称}}）')" class="mb-2" />
          <div class="d-flex ga-2 flex-wrap mb-2">
            <v-select v-model="form.type" :items="typeOptions" item-title="title" item-value="value" :label="$t('类型')" style="max-width: 170px" />
            <v-combobox
              v-if="form.type === 'enum'"
              v-model="enumDefaultSelection"
              :items="enumDefaultOptions"
              :label="$t('默认值（枚举）')"
              class="flex-grow-1"
            />
            <v-combobox
              v-else-if="form.type === 'date'"
              v-model="form.defaultValue"
              :items="dateDefaultOptions"
              :label="$t('默认值')"
              :placeholder="$t('例如：今天、今天-7天、前2时')"
              class="flex-grow-1"
            />
            <v-text-field v-else v-model="form.defaultValue" :label="$t('默认值')" class="flex-grow-1" />
          </div>
          <div v-if="form.type === 'date'" class="text-caption rs-muted mb-2">
            {{ $t('日期默认值支持变量：现在、今天、昨天、本周、上周、本月、上月，以及 前x天 / 后x天 / 前x时 / 后x时 / 前x分钟 / 后x分钟；也可写成 今天-7天、现在+2时。') }}
          </div>
          <template v-if="form.type === 'enum'">
            <div class="d-flex ga-2 flex-wrap align-center mb-2">
              <v-select
                v-model="form.optionsSource"
                :items="optionsSources"
                item-title="title"
                item-value="value"
                :label="$t('选项来源')"
                density="compact"
                variant="outlined"
                hide-details
                style="max-width: 170px"
              />
              <template v-if="form.optionsSource === 'datasource'">
                <v-select
                  :model-value="form.optionsSourceId"
                  :items="datasourceOptions"
                  item-title="name"
                  item-value="id"
                  :label="$t('数据源')"
                  density="compact"
                  variant="outlined"
                  hide-details
                  style="max-width: 220px"
                  @update:model-value="onOptionsSourceChange"
                />
                <v-select
                  v-model="form.optionsField"
                  :items="fieldOptions"
                  :loading="loadingFields"
                  :no-data-text="loadingFields ? $t('读取列中…') : $t('该数据源没有列信息')"
                  :label="$t('列（去重后的值）')"
                  density="compact"
                  variant="outlined"
                  hide-details
                  style="max-width: 200px"
                />
                <v-btn size="small" variant="outlined" :loading="loadingOptions" @click="readOptions">{{ $t('读取选项') }}</v-btn>
              </template>
            </div>
            <template v-if="form.optionsSource === 'datasource'">
              <v-text-field
                v-model="form.optionsFilterSql"
                :label="$t('选项过滤条件（可选，WHERE，可使用其他参数）')"
                density="compact"
                variant="outlined"
                hide-details
                class="mb-2"
              />
              <div class="d-flex ga-2 align-center flex-wrap mb-2">
                <ParamPicker :parameters="all" :project="form.project" @insert="(token) => form.optionsFilterSql = (form.optionsFilterSql || '') + token" />
                <span class="text-caption rs-muted">{{ $t('例如') }} <code v-pre>"一级分类" = {{p:一级分类}}</code>{{ $t('，上级参数选好后下级选项自动收窄；不填则不过滤。') }}</span>
              </div>
            </template>
            <v-checkbox
              v-model="form.multiple"
              :label="$t('允许多选（下拉可多选，值按 JSON 数组传给 SQL）')"
              density="compact"
              hide-details
              class="mb-2"
            />
            <v-text-field
              v-if="form.optionsSource === 'manual'"
              v-model="form.optionsText"
              :label="$t('枚举选项（逗号分隔，全部自动提供）')"
              :placeholder="$t('甲,乙,丙')"
              class="mb-2"
            />
            <div v-else class="text-caption rs-muted mb-2">
              <template v-if="previewOptions.length"> {{ $t('共') }} {{ previewOptions.length }} {{ $t('个选项：') }}{{ previewOptions.slice(0, 10).join(' / ') }}{{ previewOptions.length > 10 ? ' …' : '' }}
              </template>
              <template v-else>{{ $t('点「读取选项」预览数据源里该列去重后的值。') }}</template>
            </div>
            <div class="text-caption rs-muted mb-2">{{ $t('枚举下拉默认包含「全部」，未填写默认值时按「全部」处理（查询中默认按全部）。') }}</div>
          </template>
          <v-checkbox v-model="form.optional" :label="$t('可选参数（值为空时不过滤）')" density="compact" hide-details class="mb-2" />
          <v-text-field v-model="form.description" :label="$t('说明（可选）')" />
          <v-alert v-if="formError" type="error" variant="tonal" class="mt-3">{{ formError }}</v-alert>
        </v-card-text>
        <v-card-actions>
          <v-spacer />
          <v-btn variant="text" @click="dialogOpen = false">{{ $t('取消') }}</v-btn>
          <v-btn color="primary" :loading="saving" @click="save">{{ $t('保存') }}</v-btn>
        </v-card-actions>
      </v-card>
    </v-dialog>

    <v-dialog v-model="cycleDialogOpen" max-width="620">
      <v-card>
        <v-card-title>{{ $t('周期设置') }}</v-card-title>
        <v-card-text>
          <div class="text-body-2 rs-muted mb-3">{{ $t('按项目设置日 / 周 / 月周期；日期变量（今天、本周、本月等）与日期参数默认值会按此计算。') }}</div>
          <v-select
            v-model="cycleForm.project"
            :items="cycleProjects"
            :label="$t('项目')"
            density="compact"
            variant="outlined"
            hide-details
            class="mb-3"
            @update:model-value="onCycleProjectChange"
          />
          <v-text-field
            v-model="cycleForm.dayBoundaryTime"
            :label="$t('日周期切分时刻（HH:mm）')"
            placeholder="07:00"
            density="compact"
            variant="outlined"
            :hint="$t('日周期 = 当天该时刻 ~ 次日同一时刻；默认 00:00，例如 07:00 即 07:00 ~ 次日 07:00。')"
            persistent-hint
            class="mb-3"
          />
          <div class="d-flex ga-3 flex-wrap mb-3">
            <v-select
              v-model="cycleForm.weekStartDay"
              :items="weekdayOptions"
              item-title="title"
              item-value="value"
              :label="$t('周周期起始日')"
              density="compact"
              variant="outlined"
              hide-details
              style="max-width: 220px"
            />
            <v-text-field
              v-model="cycleForm.weekBoundaryTime"
              :label="$t('周周期切分时刻（HH:mm）')"
              placeholder="00:00"
              density="compact"
              variant="outlined"
              hide-details
              style="max-width: 220px"
            />
          </div>
          <div class="text-caption rs-muted mb-3">{{ $t('周周期 = 每周所选起始日的切分时刻 ~ 下周同一时刻；例如周四 00:00 ~ 下周四 00:00。') }}</div>
          <div class="d-flex ga-3 flex-wrap mb-2">
            <v-text-field
              v-model.number="cycleForm.monthStartDay"
              type="number"
              min="1"
              max="31"
              :label="$t('月周期起始日（1–31）')"
              density="compact"
              variant="outlined"
              hide-details
              style="max-width: 220px"
            />
            <v-text-field
              v-model="cycleForm.monthBoundaryTime"
              :label="$t('月周期切分时刻（HH:mm）')"
              placeholder="00:00"
              density="compact"
              variant="outlined"
              hide-details
              style="max-width: 220px"
            />
          </div>
          <div class="text-caption rs-muted mb-2">{{ $t('月周期 = 每月所选日期的切分时刻 ~ 下月同一时刻；例如每月 25 号 00:00 ~ 下月 25 号 00:00，当月没有该日时取月末。') }}</div>
          <div class="text-caption rs-muted mb-2">{{ cycleSummary }}</div>
          <v-alert v-if="cycleError" type="error" variant="tonal" density="compact" class="mt-2">{{ cycleError }}</v-alert>
        </v-card-text>
        <v-card-actions>
          <v-spacer />
          <v-btn variant="text" @click="cycleDialogOpen = false">{{ $t('取消') }}</v-btn>
          <v-btn color="primary" :loading="cycleSaving" @click="saveCycle">{{ $t('保存') }}</v-btn>
        </v-card-actions>
      </v-card>
    </v-dialog>
  </div>
</template>

<script setup lang="ts">
import { computed, onMounted, ref, watch } from 'vue'
import { apiFetch } from '../lib/api'
import { projectFilterTitle, useProjectFilter } from '../lib/projectFilter'
import { ALL_VALUE, dateDefaultSuggestions, parameterOptionTitle, withAllOption } from '../lib/parameters'
import { t } from '../i18n'
import { useAuthStore } from '../stores/auth'
import ParamPicker from '../components/ParamPicker.vue'

const auth = useAuthStore()

type Parameter = {
  id: string
  name: string
  project: string
  type: string
  defaultValue?: string | null
  options?: string[]
  description?: string | null
  optional?: boolean
  optionsSource?: string
  optionsSourceId?: string | null
  optionsField?: string | null
  optionsLimit?: number
  optionsFilterSql?: string | null
  optionsError?: string | null
  multiple?: boolean
}

const { projectFilter, projectOptions, setProjectNames, onProjectChange } = useProjectFilter()
const all = ref<Parameter[]>([])
const projectNames = ref<string[]>(['默认项目'])
const loading = ref(true)
const error = ref('')

const dialogOpen = ref(false)
const saving = ref(false)
const formError = ref('')
const form = ref({
  id: '',
  name: '',
  project: '默认项目',
  type: 'text',
  defaultValue: '',
  optionsText: '',
  description: '',
  optional: false,
  optionsSource: 'manual',
  optionsSourceId: '' as string | null,
  optionsField: '' as string | null,
  optionsLimit: 200,
  optionsFilterSql: '',
  multiple: false,
})

const optionsSources = computed(() => [
  { title: t('手动填写'), value: 'manual' },
  { title: t('数据源列（去重）'), value: 'datasource' },
])

const dateDefaultOptions = computed(() => dateDefaultSuggestions())

const enumDefaultOptions = computed(() => {
  const raw = form.value.optionsSource === 'datasource'
    ? previewOptions.value
    : form.value.optionsText.split(',')
  return withAllOption(raw).map(parameterOptionTitle)
})

/// Combobox displays “All” while the stored model keeps the API sentinel “全部”.
const enumDefaultSelection = computed({
  get: () => parameterOptionTitle(form.value.defaultValue || ALL_VALUE),
  set: (value: unknown) => {
    const text = String(value ?? '').trim()
    form.value.defaultValue = !text || text === t('全部') ? ALL_VALUE : text
  },
})

/// Enums always imply "全部" as the first option; never show it twice.
function optionsLabel(parameter: Parameter) {
  const raw = (parameter.options || []).map((item) => String(item ?? '').trim()).filter(Boolean)
  if (parameter.type === 'enum') return withAllOption(raw).map(parameterOptionTitle).join(' / ')
  return raw.join(' / ') || t('暂无')
}

function defaultLabel(parameter: Parameter) {
  if (parameter.type === 'enum') return parameterOptionTitle(parameter.defaultValue || ALL_VALUE)
  return parameter.defaultValue || t('暂无')
}

watch(
  () => form.value.type,
  (type) => {
    if (type === 'enum' && !form.value.defaultValue.trim()) form.value.defaultValue = ALL_VALUE
  },
)

const datasources = ref<any[]>([])
const sourceFields = ref<string[]>([])
const loadingFields = ref(false)
const loadingOptions = ref(false)
const previewOptions = ref<string[]>([])

const datasourceOptions = computed(() =>
  (datasources.value || []).map((source) => ({ id: source.id, name: source.name || source.id })),
)

const fieldOptions = computed(() => {
  if (sourceFields.value.length) return sourceFields.value
  const source = (datasources.value || []).find((item) => item.id === form.value.optionsSourceId)
  return (source?.columns || []).map((column: any) => column?.name).filter(Boolean)
})

let fieldsRequest = 0

/// Older datasources have no saved column snapshot, so read the columns on demand.
async function loadSourceFields() {
  const request = ++fieldsRequest
  sourceFields.value = []
  const id = form.value.optionsSourceId
  if (!id) {
    loadingFields.value = false
    return
  }
  loadingFields.value = true
  try {
    const res = await apiFetch<{ columns: { name: string }[] }>('/api/sources/columns', {
      method: 'POST',
      body: JSON.stringify({ kind: 'datasource', id }),
    })
    if (request !== fieldsRequest) return
    sourceFields.value = (res.columns || []).map((column) => column.name).filter(Boolean)
  } catch (e: any) {
    if (request !== fieldsRequest) return
    formError.value = e?.message || t('读取数据源列失败')
  } finally {
    if (request === fieldsRequest) loadingFields.value = false
  }
}

/// Only a user-driven datasource change clears the column; opening Edit keeps the saved one.
async function onOptionsSourceChange(value: unknown) {
  const next = String(value ?? '').trim() || null
  if (next === form.value.optionsSourceId) return
  form.value.optionsSourceId = next
  form.value.optionsField = null
  previewOptions.value = []
  await loadSourceFields()
}

function sourceLabel(parameter: Parameter) {
  const source = (datasources.value || []).find((item) => item.id === (parameter as any).optionsSourceId)
  const name = source?.name || (parameter as any).optionsSourceId || t('数据源')
  return `${name}.${(parameter as any).optionsField || '?'}`
}

async function readOptions() {
  if (!form.value.optionsSourceId || !form.value.optionsField) {
    formError.value = t('请先选择数据源和列')
    return
  }
  loadingOptions.value = true
  formError.value = ''
  try {
    const res = await apiFetch<{ options: string[] }>('/api/parameters/options/preview', {
      method: 'POST',
      body: JSON.stringify({
        dataSourceId: form.value.optionsSourceId,
        field: form.value.optionsField,
        project: form.value.project,
        limit: form.value.optionsLimit,
        filterSql: form.value.optionsFilterSql,
      }),
    })
    previewOptions.value = res.options || []
  } catch (e: any) {
    formError.value = e?.message || t('读取选项失败')
  } finally {
    loadingOptions.value = false
  }
}

const typeOptions = computed(() => [
  { title: t('数值'), value: 'number' },
  { title: t('文本'), value: 'text' },
  { title: t('布尔'), value: 'bool' },
  { title: t('日期'), value: 'date' },
  { title: t('枚举'), value: 'enum' },
])

const filtered = computed(() =>
  projectFilter.value === '全部项目'
    ? all.value
    : all.value.filter((parameter) => (parameter.project || '默认项目') === projectFilter.value),
)

function typeLabel(type: string) {
  return typeOptions.value.find((option) => option.value === type)?.title || type
}

async function load() {
  loading.value = true
  error.value = ''
  try {
    all.value = await apiFetch<Parameter[]>('/api/parameters')
    setProjectNames(all.value.map((parameter) => parameter.project || '默认项目'))
    try {
      const state = await apiFetch<any>('/api/state')
      datasources.value = state.datasources || []
    } catch {
      datasources.value = []
    }
    try {
      const projects = await apiFetch<any[]>('/api/projects')
      projectNames.value = (projects || []).map((project) => project.name || '默认项目')
    } catch {
      projectNames.value = [...new Set(all.value.map((parameter) => parameter.project || '默认项目'))]
    }
    if (!projectNames.value.includes('默认项目')) projectNames.value.unshift('默认项目')
  } catch (e: any) {
    error.value = e?.message || t('加载失败')
  } finally {
    loading.value = false
  }
}

function openNew() {
  formError.value = ''
  form.value = {
    id: '',
    name: '',
    project: projectFilter.value !== '全部项目' ? projectFilter.value : '默认项目',
    type: 'text',
    defaultValue: '',
    optionsText: '',
    description: '',
    optional: false,
    optionsSource: 'manual',
    optionsSourceId: null,
    optionsField: null,
    optionsLimit: 200,
    optionsFilterSql: '',
    multiple: false,
  }
  previewOptions.value = []
  dialogOpen.value = true
}

function openEdit(parameter: Parameter) {
  formError.value = ''
  form.value = {
    id: parameter.id,
    name: parameter.name,
    project: parameter.project || '默认项目',
    type: parameter.type || 'text',
    defaultValue: parameter.type === 'enum' ? (parameter.defaultValue || ALL_VALUE) : (parameter.defaultValue || ''),
    optionsText: parameter.optionsSource === 'datasource' ? '' : (parameter.options || []).join(','),
    description: parameter.description || '',
    optional: !!parameter.optional,
    optionsSource: parameter.optionsSource === 'datasource' ? 'datasource' : 'manual',
    optionsSourceId: parameter.optionsSourceId || null,
    optionsField: parameter.optionsField || null,
    optionsLimit: parameter.optionsLimit || 200,
    optionsFilterSql: parameter.optionsFilterSql || '',
    multiple: !!parameter.multiple,
  }
  previewOptions.value = parameter.options || []
  if (form.value.optionsSource === 'datasource' && form.value.optionsSourceId) {
    loadSourceFields()
  }
  dialogOpen.value = true
}

async function save() {
  formError.value = ''
  if (!form.value.name.trim()) {
    formError.value = t('请填写参数名')
    return
  }
  saving.value = true
  try {
    await apiFetch('/api/parameters', {
      method: 'POST',
      body: JSON.stringify({
        id: form.value.id || '',
        name: form.value.name.trim(),
        project: form.value.project,
        type: form.value.type,
        defaultValue: form.value.type === 'enum' ? (form.value.defaultValue || ALL_VALUE) : form.value.defaultValue,
        options: form.value.type === 'enum' && form.value.optionsSource === 'manual'
          ? form.value.optionsText.split(',').map((item) => item.trim()).filter((item) => item && item !== ALL_VALUE)
          : [],
        optionsSource: form.value.optionsSource,
        optionsSourceId: form.value.optionsSource === 'datasource' ? form.value.optionsSourceId : null,
        optionsField: form.value.optionsSource === 'datasource' ? form.value.optionsField : null,
        optionsLimit: form.value.optionsLimit || 200,
        optionsFilterSql: form.value.type === 'enum' && form.value.optionsSource === 'datasource'
          ? (form.value.optionsFilterSql || '').trim() || null
          : null,
        multiple: form.value.type === 'enum' ? form.value.multiple : false,
        description: form.value.description,
        optional: form.value.optional,
      }),
    })
    dialogOpen.value = false
    await load()
  } catch (e: any) {
    formError.value = e?.message || t('保存失败')
  } finally {
    saving.value = false
  }
}

async function remove(parameter: Parameter) {
  if (!confirm(t('删除参数「{name}」？引用它的 SQL 会报「参数未定义」。', { name: parameter.name }))) return
  try {
    await apiFetch(`/api/parameters/${encodeURIComponent(parameter.id)}`, { method: 'DELETE' })
    await load()
  } catch (e: any) {
    alert(e?.message || t('删除失败'))
  }
}

const weekdayOptions = computed(() => [
  { title: t('周一'), value: 1 },
  { title: t('周二'), value: 2 },
  { title: t('周三'), value: 3 },
  { title: t('周四'), value: 4 },
  { title: t('周五'), value: 5 },
  { title: t('周六'), value: 6 },
  { title: t('周日'), value: 7 },
])

const cycleDialogOpen = ref(false)
const cycleSaving = ref(false)
const cycleError = ref('')
const cycleProjects = ref<string[]>([])
const cycleByProject = ref<Record<string, any>>({})
const cycleForm = ref({
  project: '',
  dayBoundaryTime: '00:00',
  weekStartDay: 1,
  weekBoundaryTime: '00:00',
  monthStartDay: 1,
  monthBoundaryTime: '00:00',
})

function applyCycleForm(project: string) {
  const cycle = cycleByProject.value[project] || {}
  cycleForm.value.dayBoundaryTime = String(cycle.dayBoundaryTime || '00:00')
  cycleForm.value.weekStartDay = Number(cycle.weekStartDay) || 1
  cycleForm.value.weekBoundaryTime = String(cycle.weekBoundaryTime || '00:00')
  cycleForm.value.monthStartDay = Number(cycle.monthStartDay) || 1
  cycleForm.value.monthBoundaryTime = String(cycle.monthBoundaryTime || '00:00')
}

function onCycleProjectChange(project: unknown) {
  cycleError.value = ''
  applyCycleForm(String(project || ''))
}

async function openCycleSettings() {
  cycleError.value = ''
  let projects: any[] = []
  try {
    projects = await apiFetch<any[]>('/api/projects')
  } catch (e: any) {
    error.value = e?.message || t('加载项目失败')
    return
  }
  cycleProjects.value = projects.map((project) => String(project?.name || project?.id || '').trim()).filter(Boolean)
  const byProject: Record<string, any> = {}
  for (const project of projects) {
    const name = String(project?.name || project?.id || '').trim()
    if (name) byProject[name] = project?.periodCycle || {}
  }
  cycleByProject.value = byProject
  const preferred =
    projectFilter.value !== '全部项目' && cycleProjects.value.includes(projectFilter.value)
      ? projectFilter.value
      : (cycleProjects.value.includes('默认项目') ? '默认项目' : (cycleProjects.value[0] || '默认项目'))
  cycleForm.value.project = preferred
  applyCycleForm(preferred)
  cycleDialogOpen.value = true
}

const cycleSummary = computed(() => {
  const dayTime = String(cycleForm.value.dayBoundaryTime || '00:00').trim() || '00:00'
  const weekTime = String(cycleForm.value.weekBoundaryTime || '00:00').trim() || '00:00'
  const monthTime = String(cycleForm.value.monthBoundaryTime || '00:00').trim() || '00:00'
  const weekday = weekdayOptions.value.find((item) => item.value === Number(cycleForm.value.weekStartDay))?.title || ''
  const day = Number(cycleForm.value.monthStartDay) || 1
  return t('日周期：每天 {dayTime} ~ 次日 {dayTime}；周周期：每周{weekday} {weekTime} ~ 下{weekday} {weekTime}；月周期：每月 {day} 号 {monthTime} ~ 下月 {day} 号 {monthTime}', {
    dayTime,
    weekTime,
    monthTime,
    weekday,
    day,
  })
})

async function saveCycle() {
  const project = String(cycleForm.value.project || '').trim()
  const dayBoundaryTime = String(cycleForm.value.dayBoundaryTime || '').trim()
  const weekBoundaryTime = String(cycleForm.value.weekBoundaryTime || '').trim()
  const monthBoundaryTime = String(cycleForm.value.monthBoundaryTime || '').trim()
  const weekStartDay = Number(cycleForm.value.weekStartDay)
  const monthStartDay = Number(cycleForm.value.monthStartDay)
  const timePattern = /^([01]?\d|2[0-3]):[0-5]\d$/
  if (!project) {
    cycleError.value = t('请选择项目')
    return
  }
  if (!timePattern.test(dayBoundaryTime) || !timePattern.test(weekBoundaryTime) || !timePattern.test(monthBoundaryTime)) {
    cycleError.value = t('周期切分时刻格式应为 HH:mm（00:00–23:59）')
    return
  }
  if (!Number.isInteger(weekStartDay) || weekStartDay < 1 || weekStartDay > 7) {
    cycleError.value = t('周周期起始日必须在 1–7 之间（1=周一，7=周日）')
    return
  }
  if (!Number.isInteger(monthStartDay) || monthStartDay < 1 || monthStartDay > 31) {
    cycleError.value = t('月周期起始日必须在 1–31 之间')
    return
  }
  cycleSaving.value = true
  cycleError.value = ''
  try {
    const res = await apiFetch<any>('/api/projects/period-cycle', {
      method: 'POST',
      body: JSON.stringify({
        project,
        dayBoundaryTime,
        weekStartDay,
        weekBoundaryTime,
        monthStartDay,
        monthBoundaryTime,
      }),
    })
    cycleByProject.value[project] = res?.periodCycle || {
      dayBoundaryTime,
      weekStartDay,
      weekBoundaryTime,
      monthStartDay,
      monthBoundaryTime,
    }
    cycleDialogOpen.value = false
    await load()
  } catch (e: any) {
    cycleError.value = e?.message || t('保存失败')
  } finally {
    cycleSaving.value = false
  }
}

onMounted(load)
</script>
