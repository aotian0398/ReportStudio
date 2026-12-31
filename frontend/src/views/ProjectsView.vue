<template>
  <div class="rs-page">
    <div class="rs-page-header">
      <div>
        <h1 class="rs-page-title">{{ $t('项目管理') }}</h1>
        <p class="rs-page-subtitle"> {{ $t('按项目组织数据源、度量值、表格、模板与报告设计器。删除项目时，里面的内容会移到「默认项目」。') }} </p>
      </div>
      <div class="rs-page-actions">
        <v-btn variant="outlined" prepend-icon="mdi-refresh" :loading="loading" @click="load">{{ $t('刷新') }}</v-btn>
        <v-btn v-if="auth.canManageTenant" color="primary" prepend-icon="mdi-plus" @click="openNew">{{ $t('新建项目') }}</v-btn>
      </div>
    </div>

    <v-alert v-if="error" type="error" variant="tonal" class="mb-4">{{ error }}</v-alert>

    <div v-if="loading" class="py-12 text-center">
      <v-progress-circular indeterminate color="primary" />
    </div>

    <div v-else-if="!projects.length" class="rs-empty">
      <div class="rs-empty-title">{{ $t('还没有项目') }}</div>
      <div class="rs-empty-text">{{ $t('新建一个项目，然后在各个列表页把数据源 / 表格 / 模板归到它下面。') }}</div>
    </div>

    <v-row v-else dense>
      <v-col v-for="project in projects" :key="project.id" cols="12" md="6" lg="4">
        <v-card variant="outlined" class="project-card h-100">
          <v-card-title class="d-flex align-center ga-2 py-3">
            <v-icon icon="mdi-folder-outline" size="20" />
            <span class="text-subtitle-1">{{ project.name }}</span>
            <v-chip v-if="project.isDefault" size="x-small" variant="tonal" color="primary">{{ $t('默认') }}</v-chip>
            <v-spacer />
            <v-chip size="x-small" variant="text">{{ project.total }} {{ $t('项') }}</v-chip>
          </v-card-title>

          <v-card-text class="pb-1">
            <div class="text-body-2 rs-muted mb-3">{{ project.description || $t('（没有说明）') }}</div>
            <div class="d-flex flex-wrap ga-2">
              <v-chip size="x-small" variant="tonal">{{ $t('数据源') }} {{ project.datasources }}</v-chip>
              <v-chip size="x-small" variant="tonal">{{ $t('度量值') }} {{ project.metrics }}</v-chip>
              <v-chip size="x-small" variant="tonal">{{ $t('表格') }} {{ project.tables }}</v-chip>
              <v-chip size="x-small" variant="tonal">{{ $t('表格布局') }} {{ project.tableLayouts || 0 }}</v-chip>
              <v-chip size="x-small" variant="tonal">{{ $t('模板') }} {{ project.templates }}</v-chip>
              <v-chip size="x-small" variant="tonal">{{ $t('报告设计器') }} {{ project.dashboards }}</v-chip>
            <v-chip size="x-small" variant="tonal">{{ $t('参数') }} {{ project.parameters }}</v-chip>
            <v-chip size="x-small" variant="tonal">{{ $t('定时') }} {{ project.schedules }}</v-chip>
            <v-chip size="x-small" variant="tonal">{{ $t('告警') }} {{ project.alerts }}</v-chip>
            </div>
          </v-card-text>

          <v-card-actions>
            <v-btn size="small" variant="text" prepend-icon="mdi-open-in-new" @click="openProject(project)"> {{ $t('打开') }} </v-btn>
            <v-spacer />
            <v-btn size="small" variant="text" prepend-icon="mdi-tune-variant" @click="openParams(project)">{{ $t('参数') }}</v-btn>
            <v-btn v-if="auth.canManageTenant" size="small" variant="text" prepend-icon="mdi-pencil" @click="openEdit(project)">{{ $t('编辑') }}</v-btn>
            <v-btn
              v-if="auth.canManageTenant"
              size="small"
              variant="text"
              color="error"
              prepend-icon="mdi-delete-outline"
              :disabled="project.isDefault"
              @click="remove(project)"
            > {{ $t('删除') }} </v-btn>
          </v-card-actions>
        </v-card>
      </v-col>
    </v-row>

    <v-dialog v-model="dialogOpen" max-width="520">
      <v-card>
        <v-card-title>{{ editingId ? $t('编辑项目') : $t('新建项目') }}</v-card-title>
        <v-card-text>
          <v-text-field v-model="form.name" :label="$t('项目名称')" class="mb-3" :disabled="form.isDefault" />
          <v-textarea v-model="form.description" :label="$t('说明（可选）')" rows="3" />
          <v-alert v-if="formError" type="error" variant="tonal" class="mt-3">{{ formError }}</v-alert>
          <v-alert v-if="editingId && !form.isDefault" type="info" variant="tonal" density="compact" class="mt-3"> {{ $t('改名后，这个项目下的数据源 / 度量值 / 表格 / 模板 / 报告设计器会一起迁移到新名字。') }} </v-alert>
        </v-card-text>
        <v-card-actions>
          <v-spacer />
          <v-btn variant="text" @click="dialogOpen = false">{{ $t('取消') }}</v-btn>
          <v-btn color="primary" :loading="saving" @click="save">{{ $t('保存') }}</v-btn>
        </v-card-actions>
      </v-card>
    </v-dialog>
    <v-dialog v-model="paramDialog" max-width="820">
      <v-card>
        <v-card-title>{{ $t('项目参数 ·') }} {{ paramProject?.name }}</v-card-title>
        <v-card-text>
          <div class="text-caption rs-muted mb-3"> {{ $t('数据源 / 度量值 / 表格的 SQL 用') }} <code v-pre>{{p:参数名}}</code> {{ $t('引用这里的参数；类型决定 SQL 里的写法与报告设计器输入控件。') }} </div>
          <v-table v-if="params.length" density="compact">
            <thead>
              <tr><th>{{ $t('参数名') }}</th><th>{{ $t('类型') }}</th><th>{{ $t('默认值') }}</th><th>{{ $t('选项') }}</th><th>{{ $t('说明') }}</th><th /></tr>
            </thead>
            <tbody>
              <tr v-for="parameter in params" :key="parameter.id">
                <td>{{ parameter.name }}</td>
                <td>{{ parameter.type }}</td>
                <td>{{ defaultLabel(parameter) }}</td>
                <td>{{ paramOptionsLabel(parameter) }}</td>
                <td>{{ parameter.description || $t('暂无') }}</td>
                <td class="text-right">
                  <v-btn size="x-small" variant="text" @click="editParam(parameter)">{{ $t('编辑') }}</v-btn>
                  <v-btn size="x-small" variant="text" color="error" @click="removeParam(parameter)">{{ $t('删除') }}</v-btn>
                </td>
              </tr>
            </tbody>
          </v-table>
          <div v-else class="text-body-2 rs-muted mb-3">{{ $t('还没有参数，先在下面新增一个。') }}</div>

          <v-divider class="my-4" />
          <div class="text-subtitle-2 mb-2">{{ paramForm.id ? $t('编辑参数') : $t('新增参数') }}</div>
          <div class="d-flex ga-2 flex-wrap mb-2">
            <v-text-field v-model="paramForm.name" :label="$t('参数名')" density="compact" variant="outlined" hide-details style="max-width: 190px" />
            <v-select v-model="paramForm.type" :items="paramTypeOptions" item-title="title" item-value="value" :label="$t('类型')" density="compact" variant="outlined" hide-details style="max-width: 150px" @update:model-value="onParamTypeChange" />
            <v-combobox
              v-if="paramForm.type === 'enum'"
              v-model="paramEnumDefaultSelection"
              :items="paramEnumDefaultOptions"
              :label="$t('默认值（枚举）')"
              density="compact"
              variant="outlined"
              hide-details
              style="max-width: 190px"
            />
            <v-combobox
              v-else-if="paramForm.type === 'date'"
              v-model="paramForm.defaultValue"
              :items="paramDateDefaultOptions"
              :label="$t('默认值')"
              :placeholder="$t('例如：今天、今天-7天、前2时')"
              density="compact"
              variant="outlined"
              hide-details
              style="max-width: 190px"
            />
            <v-text-field v-else v-model="paramForm.defaultValue" :label="$t('默认值')" density="compact" variant="outlined" hide-details style="max-width: 190px" />
          </div>
          <div v-if="paramForm.type === 'date'" class="text-caption rs-muted mb-2">
            {{ $t('日期默认值支持变量：现在、今天、昨天、本周、上周、本月、上月，以及 前x天 / 后x天 / 前x时 / 后x时 / 前x分钟 / 后x分钟；也可写成 今天-7天、现在+2时。') }}
          </div>
          <v-text-field v-model="paramForm.optionsText" :label="$t('枚举选项（逗号分隔，全部自动提供）')" density="compact" variant="outlined" hide-details class="mb-2" />
          <v-text-field v-model="paramForm.description" :label="$t('说明（可选）')" density="compact" variant="outlined" hide-details class="mb-2" />
          <v-alert v-if="paramError" type="error" variant="tonal" density="compact" class="mb-2">{{ paramError }}</v-alert>
          <div class="d-flex ga-2">
            <v-btn color="primary" :loading="paramSaving" @click="saveParam">{{ paramForm.id ? $t('保存修改') : $t('新增参数') }}</v-btn>
            <v-btn v-if="paramForm.id" variant="text" @click="resetParamForm">{{ $t('取消编辑') }}</v-btn>
          </div>
        </v-card-text>
        <v-card-actions>
          <v-spacer />
          <v-btn variant="text" @click="paramDialog = false">{{ $t('关闭') }}</v-btn>
        </v-card-actions>
      </v-card>
    </v-dialog>
  </div>
</template>

<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import { useRouter } from 'vue-router'
import { apiFetch, type ApiSchemas } from '../lib/api'
import { ALL_VALUE, dateDefaultSuggestions, parameterOptionTitle, withAllOption } from '../lib/parameters'
import { t } from '../i18n'
import { useAuthStore } from '../stores/auth'

const auth = useAuthStore()

type Project = {
  id: string
  name: string
  description?: string | null
  total: number
  datasources: number
  metrics: number
  tables: number
  tableLayouts?: number
  templates: number
  dashboards: number
  parameters: number
  schedules: number
  alerts: number
  isDefault: boolean
  updatedAt?: string
}

const router = useRouter()
const projects = ref<Project[]>([])
const loading = ref(true)
const error = ref('')

const dialogOpen = ref(false)
const saving = ref(false)
const formError = ref('')
const editingId = ref('')
const form = ref({ name: '', description: '', isDefault: false })

async function load() {
  loading.value = true
  error.value = ''
  try {
    projects.value = await apiFetch<Project[]>('/api/projects')
  } catch (e: any) {
    error.value = e?.message || t('加载项目失败')
  } finally {
    loading.value = false
  }
}

function openNew() {
  editingId.value = ''
  formError.value = ''
  form.value = { name: '', description: '', isDefault: false }
  dialogOpen.value = true
}

function openEdit(project: Project) {
  editingId.value = project.id
  formError.value = ''
  form.value = {
    name: project.name,
    description: project.description || '',
    isDefault: !!project.isDefault,
  }
  dialogOpen.value = true
}

async function save() {
  const name = form.value.name.trim()
  if (!name) {
    formError.value = t('请填写项目名称')
    return
  }
  saving.value = true
  formError.value = ''
  try {
    const payload: ApiSchemas['ProjectDefinition'] = {
      id: editingId.value || '',
      name,
      description: form.value.description.trim(),
    }
    await apiFetch('/api/projects', {
      method: 'POST',
      body: JSON.stringify(payload),
    })
    dialogOpen.value = false
    await load()
  } catch (e: any) {
    formError.value = e?.message || t('保存失败')
  } finally {
    saving.value = false
  }
}

async function remove(project: Project) {
  if (!confirm(t('删除项目「{name}」？里面的 {count} 项内容会移到「默认项目」。', { name: project.name, count: project.total }))) return
  try {
    await apiFetch(`/api/projects/${encodeURIComponent(project.id)}`, { method: 'DELETE' })
    await load()
  } catch (e: any) {
    alert(e?.message || t('删除失败'))
  }
}

// ---------------------------------------------------------------- parameters

const paramDialog = ref(false)
const paramProject = ref<Project | null>(null)
const params = ref<any[]>([])
const paramSaving = ref(false)
const paramError = ref('')
const paramForm = ref({ id: '', name: '', type: 'text', defaultValue: '', optionsText: '', description: '' })

const paramDateDefaultOptions = computed(() => dateDefaultSuggestions())

const paramTypeOptions = computed(() => [
  { title: t('数值'), value: 'number' },
  { title: t('文本'), value: 'text' },
  { title: t('布尔'), value: 'bool' },
  { title: t('日期'), value: 'date' },
  { title: t('枚举'), value: 'enum' },
])

const paramEnumDefaultOptions = computed(() =>
  withAllOption(paramForm.value.optionsText.split(',')).map(parameterOptionTitle),
)

const paramEnumDefaultSelection = computed({
  get: () => parameterOptionTitle(paramForm.value.defaultValue || ALL_VALUE),
  set: (value: unknown) => {
    const text = String(value ?? '').trim()
    paramForm.value.defaultValue = !text || text === t('全部') ? ALL_VALUE : text
  },
})

function onParamTypeChange(type: unknown) {
  if (type === 'enum' && !paramForm.value.defaultValue.trim()) paramForm.value.defaultValue = ALL_VALUE
}

function paramOptionsLabel(parameter: any) {
  const raw = (parameter.options || []).map((item: any) => String(item ?? '').trim()).filter(Boolean)
  if (parameter.type === 'enum') return withAllOption(raw).map(parameterOptionTitle).join(' / ')
  return raw.join(' / ') || t('暂无')
}

function defaultLabel(parameter: any) {
  if (parameter.type === 'enum') return parameterOptionTitle(parameter.defaultValue || ALL_VALUE)
  return parameter.defaultValue || t('暂无')
}

function resetParamForm() {
  paramForm.value = { id: '', name: '', type: 'text', defaultValue: '', optionsText: '', description: '' }
  paramError.value = ''
}

async function openParams(project: Project) {
  paramProject.value = project
  paramDialog.value = true
  resetParamForm()
  await loadParams()
}

async function loadParams() {
  const project = paramProject.value
  if (!project) return
  try {
    const all = await apiFetch<any[]>('/api/parameters')
    params.value = (all || []).filter((item) => (item.project || '默认项目') === project.name)
  } catch (e: any) {
    paramError.value = e?.message || t('加载参数失败')
  }
}

function editParam(parameter: any) {
  paramForm.value = {
    id: parameter.id,
    name: parameter.name || '',
    type: parameter.type || 'text',
    defaultValue: parameter.type === 'enum' ? (parameter.defaultValue || ALL_VALUE) : (parameter.defaultValue || ''),
    optionsText: (parameter.options || []).join(','),
    description: parameter.description || '',
  }
  paramError.value = ''
}

async function saveParam() {
  const project = paramProject.value
  if (!project) return
  paramError.value = ''
  paramSaving.value = true
  try {
    await apiFetch('/api/parameters', {
      method: 'POST',
      body: JSON.stringify({
        id: paramForm.value.id || '',
        name: paramForm.value.name,
        project: project.name,
        type: paramForm.value.type,
        defaultValue: paramForm.value.type === 'enum' ? (paramForm.value.defaultValue || ALL_VALUE) : paramForm.value.defaultValue,
        options: paramForm.value.type === 'enum'
          ? paramForm.value.optionsText.split(',').map((item) => item.trim()).filter((item) => item && item !== ALL_VALUE)
          : [],
        description: paramForm.value.description,
      }),
    })
    resetParamForm()
    await loadParams()
  } catch (e: any) {
    paramError.value = e?.message || t('保存失败')
  } finally {
    paramSaving.value = false
  }
}

async function removeParam(parameter: any) {
  if (!confirm(t('删除参数「{name}」？引用它的 SQL 会报「参数未定义」。', { name: parameter.name }))) return
  try {
    await apiFetch(`/api/parameters/${encodeURIComponent(parameter.id)}`, { method: 'DELETE' })
    await loadParams()
  } catch (e: any) {
    alert(e?.message || t('删除失败'))
  }
}

function openProject(project: Project) {
  void router.push({ path: '/datasources', query: { project: project.name } })
}

onMounted(load)
</script>
