<template>
  <div class="rs-page">
    <div class="rs-page-header">
      <div>
        <h1 class="rs-page-title">参数</h1>
        <p class="rs-page-subtitle">
          项目级参数：数据源 / 度量值 / 表格的 SQL 用 <code v-pre>{{p:参数名}}</code> 引用，看板输入卡片按类型选择控件。
        </p>
      </div>
      <div class="rs-page-actions">
        <v-btn variant="outlined" prepend-icon="mdi-refresh" :loading="loading" @click="load">刷新</v-btn>
        <v-btn color="primary" prepend-icon="mdi-plus" @click="openNew">新增参数</v-btn>
      </div>
    </div>

    <div class="rs-search-card">
      <div class="rs-search-row">
        <v-select
          v-model="projectFilter"
          :items="projectOptions"
          label="按项目筛选"
          density="compact"
          variant="outlined"
          hide-details
          prepend-inner-icon="mdi-folder-outline"
          class="rs-filter-select"
          @update:model-value="onProjectChange"
        />
        <v-spacer />
        <span class="rs-count">共 <b>{{ filtered.length }}</b> 个参数</span>
      </div>
    </div>

    <v-alert v-if="error" type="error" variant="tonal" class="mb-4">{{ error }}</v-alert>

    <v-table v-if="!loading && filtered.length" density="compact">
      <thead>
        <tr><th>参数名</th><th>项目</th><th>类型</th><th>默认值</th><th>选项</th><th>说明</th><th /></tr>
      </thead>
      <tbody>
        <tr v-for="parameter in filtered" :key="parameter.id">
          <td><code v-pre>{{p:</code>{{ parameter.name }}<code v-pre>}}</code></td>
          <td>{{ parameter.project }}</td>
          <td>{{ typeLabel(parameter.type) }}</td>
          <td>{{ parameter.defaultValue || (parameter.type === 'enum' ? '全部' : '暂无') }}</td>
          <td>
            <template v-if="parameter.optionsSource === 'datasource'">
              <v-chip size="x-small" variant="tonal" color="primary">来自 {{ sourceLabel(parameter) }}</v-chip>
            </template>
            <template v-else>{{ optionsLabel(parameter) }}</template>
          </td>
          <td>{{ parameter.description || '暂无' }}<v-chip v-if="parameter.optional" size="x-small" variant="tonal" class="ml-2">可选</v-chip></td>
          <td class="text-right">
            <v-btn size="x-small" variant="text" @click="openEdit(parameter)">编辑</v-btn>
            <v-btn size="x-small" variant="text" color="error" @click="remove(parameter)">删除</v-btn>
          </td>
        </tr>
      </tbody>
    </v-table>
    <div v-else-if="!loading && !error" class="rs-empty">
      <div class="rs-empty-title">还没有参数</div>
      <div class="rs-empty-text">先在这个项目里新增一个参数，再在数据源 SQL 里用下拉框插入它。</div>
    </div>

    <v-dialog v-model="dialogOpen" max-width="560">
      <v-card>
        <v-card-title>{{ form.id ? '编辑参数' : '新增参数' }}</v-card-title>
        <v-card-text>
          <v-select
            v-model="form.project"
            :items="projectNames"
            label="所属项目"
            density="compact"
            variant="outlined"
            hide-details
            class="mb-2"
          />
          <v-text-field v-model="form.name" label="参数名（SQL 里的 {{p:名称}}）" class="mb-2" />
          <div class="d-flex ga-2 flex-wrap mb-2">
            <v-select v-model="form.type" :items="typeOptions" item-title="title" item-value="value" label="类型" style="max-width: 170px" />
            <v-combobox
              v-if="form.type === 'enum'"
              v-model="form.defaultValue"
              :items="enumDefaultOptions"
              label="默认值（枚举）"
              class="flex-grow-1"
            />
            <v-text-field v-else v-model="form.defaultValue" label="默认值" class="flex-grow-1" />
          </div>
          <template v-if="form.type === 'enum'">
            <div class="d-flex ga-2 flex-wrap align-center mb-2">
              <v-select
                v-model="form.optionsSource"
                :items="optionsSources"
                item-title="title"
                item-value="value"
                label="选项来源"
                density="compact"
                variant="outlined"
                hide-details
                style="max-width: 170px"
              />
              <template v-if="form.optionsSource === 'datasource'">
                <v-select
                  v-model="form.optionsSourceId"
                  :items="datasourceOptions"
                  item-title="name"
                  item-value="id"
                  label="数据源"
                  density="compact"
                  variant="outlined"
                  hide-details
                  style="max-width: 220px"
                  @update:model-value="form.optionsField = null"
                />
                <v-select
                  v-model="form.optionsField"
                  :items="fieldOptions"
                  :loading="loadingFields"
                  :no-data-text="loadingFields ? '读取列中…' : '该数据源没有列信息'"
                  label="列（去重后的值）"
                  density="compact"
                  variant="outlined"
                  hide-details
                  style="max-width: 200px"
                />
                <v-btn size="small" variant="outlined" :loading="loadingOptions" @click="readOptions">读取选项</v-btn>
              </template>
            </div>
            <template v-if="form.optionsSource === 'datasource'">
              <v-text-field
                v-model="form.optionsFilterSql"
                label="选项过滤条件（可选，WHERE，可使用其他参数）"
                density="compact"
                variant="outlined"
                hide-details
                class="mb-2"
              />
              <div class="d-flex ga-2 align-center flex-wrap mb-2">
                <ParamPicker :parameters="all" :project="form.project" @insert="(token) => form.optionsFilterSql = (form.optionsFilterSql || '') + token" />
                <span class="text-caption rs-muted">例如 <code v-pre>"一级分类" = {{p:一级分类}}</code>，上级参数选好后下级选项自动收窄；不填则不过滤。</span>
              </div>
            </template>
            <v-checkbox
              v-model="form.multiple"
              label="允许多选（下拉可多选，值按 JSON 数组传给 SQL）"
              density="compact"
              hide-details
              class="mb-2"
            />
            <v-text-field
              v-if="form.optionsSource === 'manual'"
              v-model="form.optionsText"
              label="枚举选项（逗号分隔，全部自动提供）"
              placeholder="甲,乙,丙"
              class="mb-2"
            />
            <div v-else class="text-caption rs-muted mb-2">
              <template v-if="previewOptions.length">
                共 {{ previewOptions.length }} 个选项：{{ previewOptions.slice(0, 10).join(' / ') }}{{ previewOptions.length > 10 ? ' …' : '' }}
              </template>
              <template v-else>点「读取选项」预览数据源里该列去重后的值。</template>
            </div>
            <div class="text-caption rs-muted mb-2">枚举下拉默认包含「全部」，未填写默认值时按「全部」处理（查询中默认按全部）。</div>
          </template>
          <v-checkbox v-model="form.optional" label="可选参数（值为空时不过滤）" density="compact" hide-details class="mb-2" />
          <v-text-field v-model="form.description" label="说明（可选）" />
          <v-alert v-if="formError" type="error" variant="tonal" class="mt-3">{{ formError }}</v-alert>
        </v-card-text>
        <v-card-actions>
          <v-spacer />
          <v-btn variant="text" @click="dialogOpen = false">取消</v-btn>
          <v-btn color="primary" :loading="saving" @click="save">保存</v-btn>
        </v-card-actions>
      </v-card>
    </v-dialog>
  </div>
</template>

<script setup lang="ts">
import { computed, onMounted, ref, watch } from 'vue'
import { apiFetch } from '../lib/api'
import { useProjectFilter } from '../lib/projectFilter'
import { ALL_VALUE, withAllOption } from '../lib/parameters'
import ParamPicker from '../components/ParamPicker.vue'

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

const optionsSources = [
  { title: '手动填写', value: 'manual' },
  { title: '数据源列（去重）', value: 'datasource' },
]

const enumDefaultOptions = computed(() => {
  const raw = form.value.optionsSource === 'datasource'
    ? previewOptions.value
    : form.value.optionsText.split(',')
  return withAllOption(raw)
})

/// Enums always imply "全部" as the first option; never show it twice.
function optionsLabel(parameter: Parameter) {
  const raw = (parameter.options || []).map((item) => String(item ?? '').trim()).filter(Boolean)
  if (parameter.type === 'enum') return withAllOption(raw).join(' / ')
  return raw.join(' / ') || '暂无'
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

/// Older datasources have no saved column snapshot, so read the columns on demand.
async function loadSourceFields() {
  sourceFields.value = []
  const id = form.value.optionsSourceId
  if (!id) return
  loadingFields.value = true
  try {
    const res = await apiFetch<{ columns: { name: string }[] }>('/api/sources/columns', {
      method: 'POST',
      body: JSON.stringify({ kind: 'datasource', id }),
    })
    sourceFields.value = (res.columns || []).map((column) => column.name).filter(Boolean)
  } catch (e: any) {
    formError.value = e?.message || '读取数据源列失败'
  } finally {
    loadingFields.value = false
  }
}

watch(
  () => form.value.optionsSourceId,
  async (value, previous) => {
    if (value === previous) return
    form.value.optionsField = null
    previewOptions.value = []
    await loadSourceFields()
  },
)

function sourceLabel(parameter: Parameter) {
  const source = (datasources.value || []).find((item) => item.id === (parameter as any).optionsSourceId)
  const name = source?.name || (parameter as any).optionsSourceId || '数据源'
  return `${name}.${(parameter as any).optionsField || '?'}`
}

async function readOptions() {
  if (!form.value.optionsSourceId || !form.value.optionsField) {
    formError.value = '请先选择数据源和列'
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
    formError.value = e?.message || '读取选项失败'
  } finally {
    loadingOptions.value = false
  }
}

const typeOptions = [
  { title: '数值', value: 'number' },
  { title: '文本', value: 'text' },
  { title: '布尔', value: 'bool' },
  { title: '日期', value: 'date' },
  { title: '枚举', value: 'enum' },
]

const filtered = computed(() =>
  projectFilter.value === '全部项目'
    ? all.value
    : all.value.filter((parameter) => (parameter.project || '默认项目') === projectFilter.value),
)

function typeLabel(type: string) {
  return typeOptions.find((option) => option.value === type)?.title || type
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
    error.value = e?.message || '加载失败'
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
    formError.value = '请填写参数名'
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
    formError.value = e?.message || '保存失败'
  } finally {
    saving.value = false
  }
}

async function remove(parameter: Parameter) {
  if (!confirm(`删除参数「${parameter.name}」？引用它的 SQL 会报「参数未定义」。`)) return
  try {
    await apiFetch(`/api/parameters/${encodeURIComponent(parameter.id)}`, { method: 'DELETE' })
    await load()
  } catch (e: any) {
    alert(e?.message || '删除失败')
  }
}

onMounted(load)
</script>
