<template>
  <div class="rs-page">
    <div class="rs-page-header">
      <div>
        <h1 class="rs-page-title">项目管理</h1>
        <p class="rs-page-subtitle">
          按项目组织数据源、度量值、表格、模板与看板。删除项目时，里面的内容会移到「默认项目」。
        </p>
      </div>
      <div class="rs-page-actions">
        <v-btn variant="outlined" prepend-icon="mdi-refresh" :loading="loading" @click="load">刷新</v-btn>
        <v-btn color="primary" prepend-icon="mdi-plus" @click="openNew">新建项目</v-btn>
      </div>
    </div>

    <v-alert v-if="error" type="error" variant="tonal" class="mb-4">{{ error }}</v-alert>

    <div v-if="loading" class="py-12 text-center">
      <v-progress-circular indeterminate color="primary" />
    </div>

    <div v-else-if="!projects.length" class="rs-empty">
      <div class="rs-empty-title">还没有项目</div>
      <div class="rs-empty-text">新建一个项目，然后在各个列表页把数据源 / 表格 / 模板归到它下面。</div>
    </div>

    <v-row v-else dense>
      <v-col v-for="project in projects" :key="project.id" cols="12" md="6" lg="4">
        <v-card variant="outlined" class="project-card h-100">
          <v-card-title class="d-flex align-center ga-2 py-3">
            <v-icon icon="mdi-folder-outline" size="20" />
            <span class="text-subtitle-1">{{ project.name }}</span>
            <v-chip v-if="project.isDefault" size="x-small" variant="tonal" color="primary">默认</v-chip>
            <v-spacer />
            <v-chip size="x-small" variant="text">{{ project.total }} 项</v-chip>
          </v-card-title>

          <v-card-text class="pb-1">
            <div class="text-body-2 rs-muted mb-3">{{ project.description || '（没有说明）' }}</div>
            <div class="d-flex flex-wrap ga-2">
              <v-chip size="x-small" variant="tonal">数据源 {{ project.datasources }}</v-chip>
              <v-chip size="x-small" variant="tonal">度量值 {{ project.metrics }}</v-chip>
              <v-chip size="x-small" variant="tonal">表格 {{ project.tables }}</v-chip>
              <v-chip size="x-small" variant="tonal">模板 {{ project.templates }}</v-chip>
              <v-chip size="x-small" variant="tonal">看板 {{ project.dashboards }}</v-chip>
            </div>
          </v-card-text>

          <v-card-actions>
            <v-btn size="small" variant="text" prepend-icon="mdi-open-in-new" @click="openProject(project)">
              打开
            </v-btn>
            <v-spacer />
            <v-btn size="small" variant="text" prepend-icon="mdi-pencil" @click="openEdit(project)">编辑</v-btn>
            <v-btn
              size="small"
              variant="text"
              color="error"
              prepend-icon="mdi-delete-outline"
              :disabled="project.isDefault"
              @click="remove(project)"
            >
              删除
            </v-btn>
          </v-card-actions>
        </v-card>
      </v-col>
    </v-row>

    <v-dialog v-model="dialogOpen" max-width="520">
      <v-card>
        <v-card-title>{{ editingId ? '编辑项目' : '新建项目' }}</v-card-title>
        <v-card-text>
          <v-text-field v-model="form.name" label="项目名称" class="mb-3" :disabled="form.isDefault" />
          <v-textarea v-model="form.description" label="说明（可选）" rows="3" />
          <v-alert v-if="formError" type="error" variant="tonal" class="mt-3">{{ formError }}</v-alert>
          <v-alert v-if="editingId && !form.isDefault" type="info" variant="tonal" density="compact" class="mt-3">
            改名后，这个项目下的数据源 / 度量值 / 表格 / 模板 / 看板会一起迁移到新名字。
          </v-alert>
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
import { onMounted, ref } from 'vue'
import { useRouter } from 'vue-router'
import { apiFetch } from '../lib/api'

type Project = {
  id: string
  name: string
  description?: string | null
  total: number
  datasources: number
  metrics: number
  tables: number
  templates: number
  dashboards: number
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
    error.value = e?.message || '加载项目失败'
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
    formError.value = '请填写项目名称'
    return
  }
  saving.value = true
  formError.value = ''
  try {
    await apiFetch('/api/projects', {
      method: 'POST',
      body: JSON.stringify({
        id: editingId.value || '',
        name,
        description: form.value.description.trim(),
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

async function remove(project: Project) {
  if (!confirm(`删除项目「${project.name}」？里面的 ${project.total} 项内容会移到「默认项目」。`)) return
  try {
    await apiFetch(`/api/projects/${encodeURIComponent(project.id)}`, { method: 'DELETE' })
    await load()
  } catch (e: any) {
    alert(e?.message || '删除失败')
  }
}

function openProject(project: Project) {
  void router.push({ path: '/datasources', query: { project: project.name } })
}

onMounted(load)
</script>
