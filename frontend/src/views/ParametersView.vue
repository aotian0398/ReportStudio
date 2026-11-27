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
          <td>{{ parameter.defaultValue || '—' }}</td>
          <td>{{ (parameter.options || []).join(' / ') || '—' }}</td>
          <td>{{ parameter.description || '—' }}<v-chip v-if="parameter.optional" size="x-small" variant="tonal" class="ml-2">可选</v-chip></td>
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
            <v-text-field v-model="form.defaultValue" label="默认值" class="flex-grow-1" />
          </div>
          <v-text-field
            v-if="form.type === 'enum'"
            v-model="form.optionsText"
            label="枚举选项（逗号分隔）"
            placeholder="甲,乙,丙"
            class="mb-2"
          />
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
import { computed, onMounted, ref } from 'vue'
import { apiFetch } from '../lib/api'
import { useProjectFilter } from '../lib/projectFilter'

type Parameter = {
  id: string
  name: string
  project: string
  type: string
  defaultValue?: string | null
  options?: string[]
  description?: string | null
  optional?: boolean
}

const { projectFilter, projectOptions, setProjectNames, onProjectChange } = useProjectFilter()
const all = ref<Parameter[]>([])
const projectNames = ref<string[]>(['默认项目'])
const loading = ref(true)
const error = ref('')

const dialogOpen = ref(false)
const saving = ref(false)
const formError = ref('')
const form = ref({ id: '', name: '', project: '默认项目', type: 'text', defaultValue: '', optionsText: '', description: '', optional: false })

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
  }
  dialogOpen.value = true
}

function openEdit(parameter: Parameter) {
  formError.value = ''
  form.value = {
    id: parameter.id,
    name: parameter.name,
    project: parameter.project || '默认项目',
    type: parameter.type || 'text',
    defaultValue: parameter.defaultValue || '',
    optionsText: (parameter.options || []).join(','),
    description: parameter.description || '',
    optional: !!parameter.optional,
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
        defaultValue: form.value.defaultValue,
        options: form.value.type === 'enum'
          ? form.value.optionsText.split(',').map((item) => item.trim()).filter(Boolean)
          : [],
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
