<template>
  <div class="rs-page">
    <div class="rs-page-header">
      <div>
        <h1 class="rs-page-title">{{ $t('报告设计器') }}</h1>
        <p class="rs-page-subtitle">{{ $t('在画布上拖放数字、图表、表格、文本与图片卡片，支持多画布、纸张预设、标尺、辅助线与离线导出。') }}</p>
      </div>
      <div class="rs-page-actions">
        <v-select
          v-model="projectFilter"
          :items="projectOptions" :item-title="projectFilterTitle"
          :label="$t('按项目筛选')"
          density="compact"
          variant="outlined"
          hide-details
          prepend-inner-icon="mdi-folder-outline"
          style="max-width: 190px"
          @update:model-value="onProjectChange"
        />
        <v-btn variant="outlined" prepend-icon="mdi-refresh" :loading="loading" @click="load">{{ $t('刷新') }}</v-btn>
        <v-btn color="primary" prepend-icon="mdi-plus" @click="openNew">{{ $t('新建报告') }}</v-btn>
      </div>
    </div>

    <v-progress-linear v-if="loading" indeterminate color="primary" rounded />

    <v-alert v-else-if="error" type="error" variant="tonal" class="ma-4">{{ error }}</v-alert>

    <div v-else-if="!filteredDashboards.length" class="dash-empty">
      <v-icon icon="mdi-view-dashboard-outline" size="46" />
      <div class="dash-empty-title">{{ $t('还没有报告') }}</div>
      <div class="dash-empty-sub">{{ $t('新建一个画布，把度量值、表格和图片组合成一页报告。') }}</div>
      <v-btn color="primary" prepend-icon="mdi-plus" @click="openNew">{{ $t('新建报告') }}</v-btn>
    </div>

    <v-row v-else>
      <v-col v-for="item in filteredDashboards" :key="item.id" cols="12" sm="6" lg="4">
        <v-card class="dash-card" variant="outlined" @click="openDesigner(item.id)">
          <div class="dash-thumb" :style="{ background: thumbBackground(item) }">
            <div class="thumb-grid">
              <span class="thumb-chip big" />
              <span class="thumb-chip" />
              <span class="thumb-chip" />
            </div>
            <v-chip size="x-small" variant="flat" color="white" class="thumb-badge">
              {{ item.width }} × {{ item.height }}
            </v-chip>
          </div>
          <v-card-text>
            <div class="dash-name">{{ item.name }}</div>
            <div class="dash-meta">
              {{ item.project }}，{{ item.canvasCount }} {{ $t('张画布，') }}{{ item.cardCount }} {{ $t('个卡片') }} </div>
            <div class="dash-meta">{{ $t('更新于') }} {{ formatDateTime(item.updatedAt) }}</div>
          </v-card-text>
          <v-card-actions class="dash-actions">
            <v-btn size="small" variant="text" prepend-icon="mdi-pencil-outline" @click.stop="openDesigner(item.id)">{{ $t('设计') }}</v-btn>
            <v-btn size="small" variant="text" prepend-icon="mdi-eye-outline" @click.stop="openPreview(item.id)">{{ $t('预览') }}</v-btn>
            <v-btn size="small" variant="text" icon="mdi-folder-outline" :title="$t('移动到文件夹')" @click.stop="askFolder(item)" />
            <v-spacer />
            <v-btn size="small" variant="text" color="error" icon="mdi-delete-outline" @click.stop="remove(item)" />
          </v-card-actions>
        </v-card>
      </v-col>
    </v-row>

    <v-dialog v-model="dialogOpen" max-width="560" persistent>
      <v-card>
        <v-card-title>{{ $t('新建报告') }}</v-card-title>
        <v-card-text>
          <v-text-field v-model="form.name" :label="$t('报告名称')" autofocus class="mb-3" />
          <v-select v-model="form.project" :items="projectChoices" :label="$t('所属项目')" density="compact" variant="outlined" hide-details class="mb-3" />
          <div class="d-flex ga-3">
            <v-select v-model="formPreset" :items="paperPresetOptions" :label="$t('纸张预设')" density="compact" variant="outlined" hide-details class="mb-3" />
            <v-select v-model="form.unit" :items="unitOptions" :label="$t('画布单位')" density="compact" variant="outlined" hide-details class="mb-3" style="max-width: 130px" />
          </div>
          <div class="d-flex ga-3">
            <v-text-field
              :model-value="displayLength(form.width, formUnit)"
              type="number"
              :label="$t('画布宽度') + ' (' + formUnit + ')'"
              class="mb-3"
              @update:model-value="(value) => setFormLength('width', value)"
            />
            <v-text-field
              :model-value="displayLength(form.height, formUnit)"
              type="number"
              :label="$t('画布高度') + ' (' + formUnit + ')'"
              class="mb-3"
              @update:model-value="(value) => setFormLength('height', value)"
            />
          </div>
          <div class="text-caption rs-muted">{{ $t('创建后可以继续添加画布，并给卡片设置画布跳转。') }}</div>
          <v-alert v-if="dialogError" type="error" variant="tonal" density="compact" class="mt-3">
            {{ dialogError }}
          </v-alert>
        </v-card-text>
        <v-card-actions>
          <v-spacer />
          <v-btn variant="text" @click="dialogOpen = false">{{ $t('取消') }}</v-btn>
          <v-btn color="primary" :loading="creating" @click="create">{{ $t('创建') }}</v-btn>
        </v-card-actions>
      </v-card>
    </v-dialog>

    <FolderMoveDialog
      v-model="folderDialog"
      kind="dashboard"
      :item="folderTarget"
      :folders="folderOptions"
      @moved="load"
    />
  </div>
</template>

<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import { useRouter } from 'vue-router'
import { apiFetch } from '../lib/api'
import { canvasBackgroundCss } from '../lib/dashboardStyle'
import { projectFilterTitle, useProjectFilter } from '../lib/projectFilter'
import { foldersFor, inFolder, loadFolders, useFolderFilter } from '../lib/folders'
import { t } from '../i18n'
import FolderMoveDialog from '../components/FolderMoveDialog.vue'
import { formatDateTime } from '../lib/format'
import {
  CUSTOM_PAPER_KEY,
  PAPER_PRESETS,
  displayLength,
  findPaperPreset,
  findPaperPresetKey,
  parseLength,
  type LengthUnit,
} from '../lib/paperPresets'

const router = useRouter()
const loading = ref(true)
const error = ref('')
const dashboards = ref<any[]>([])
const { projectFilter, projectOptions, projectChoices, setProjectNames, onProjectChange } = useProjectFilter()
const { folderFilter } = useFolderFilter()

const folderDialog = ref(false)
const folderTarget = ref<any>(null)
const folderOptions = computed(() => foldersFor('dashboard', projectFilter.value))

function askFolder(item: any) {
  folderTarget.value = item
  folderDialog.value = true
}

function thumbBackground(item: any) {
  return canvasBackgroundCss(item)
}

const filteredDashboards = computed(() => {
  const items = projectFilter.value === '全部项目'
    ? dashboards.value
    : dashboards.value.filter((item: any) => (item.project || '默认项目') === projectFilter.value)
  return folderFilter.value && folderFilter.value !== '全部分组'
    ? items.filter((item: any) => inFolder(item, folderFilter.value))
    : items
})
const dialogOpen = ref(false)
const dialogError = ref('')
const creating = ref(false)
const form = ref({ name: '', project: '默认项目', width: 1280, height: 800, unit: 'px' as LengthUnit })
const formUnit = computed<LengthUnit>(() => (form.value.unit === 'mm' ? 'mm' : 'px'))
const unitOptions = computed(() => [
  { title: 'px', value: 'px' },
  { title: 'mm', value: 'mm' },
])

function setFormLength(field: 'width' | 'height', value: unknown) {
  const px = parseLength(value, formUnit.value)
  if (!Number.isFinite(px)) return
  form.value[field] = Math.round(px * 100) / 100
}

const paperPresetOptions = computed(() => [
  { title: t('自定义'), value: CUSTOM_PAPER_KEY },
  ...PAPER_PRESETS.map((preset) => ({
    title: `${preset.name} ${t(preset.orientation === 'portrait' ? '纵向' : '横向')} · ${preset.mmWidth} × ${preset.mmHeight} mm`,
    value: preset.key,
  })),
])

const formPreset = computed({
  get: () => findPaperPresetKey(form.value.width, form.value.height),
  set: (key: string) => {
    const preset = findPaperPreset(key)
    if (!preset) return
    form.value.width = preset.width
    form.value.height = preset.height
  },
})

async function load() {
  loading.value = true
  error.value = ''
  try {
    dashboards.value = await apiFetch<any[]>('/api/dashboards')
    const projects = await apiFetch<any[]>('/api/projects')
    setProjectNames([
      ...(projects || []).map((project: any) => project?.name ?? project),
      ...dashboards.value.map((dashboard: any) => dashboard.project || '默认项目'),
    ])
  } catch (e: any) {
    error.value = e?.message || t('加载失败')
  } finally {
    loading.value = false
  }
  void loadFolders()
}

function openNew() {
  dialogError.value = ''
  form.value = {
    name: '',
    project: projectFilter.value !== '全部项目' ? projectFilter.value : '默认项目',
    width: 1280,
    height: 800,
    unit: 'px',
  }
  dialogOpen.value = true
}

function newId(prefix: string) {
  const random = (globalThis.crypto?.randomUUID?.() || Math.random().toString(16).slice(2)).replace(/-/g, '')
  return `${prefix}_${random.slice(0, 12)}`
}

async function create() {
  if (!form.value.name.trim()) {
    dialogError.value = t('请填写报告名称')
    return
  }
  creating.value = true
  dialogError.value = ''
  try {
    const payload = {
      id: newId('dash'),
      name: form.value.name.trim(),
      project: form.value.project.trim() || '默认项目',
      width: Number(form.value.width) || 1280,
      height: Number(form.value.height) || 800,
      unit: formUnit.value,
      background: '#eef2f6',
      backgroundMode: 'theme',
      canvases: [
        {
          id: newId('canvas'),
          name: t('画布 1'),
          isStart: true,
          cards: [],
        },
      ],
    }
    const saved = await apiFetch<any>('/api/dashboards', { method: 'POST', body: JSON.stringify(payload) })
    dialogOpen.value = false
    router.push(`/dashboards/${encodeURIComponent(saved.id)}`)
  } catch (e: any) {
    dialogError.value = e?.message || t('创建失败')
  } finally {
    creating.value = false
  }
}

function openDesigner(id: string) {
  router.push(`/dashboards/${encodeURIComponent(id)}`)
}

function openPreview(id: string) {
  router.push(`/dashboards/${encodeURIComponent(id)}?preview=1`)
}

async function remove(item: any) {
  if (!confirm(t('删除报告「{name}」？画布内容会一起删除。', { name: item.name }))) return
  try {
    await apiFetch(`/api/dashboards/${encodeURIComponent(item.id)}`, { method: 'DELETE' })
    await load()
  } catch (e: any) {
    alert(e?.message || t('删除失败'))
  }
}

onMounted(load)
</script>

<style scoped>
.dash-empty {
  margin: 64px auto;
  max-width: 420px;
  display: flex;
  flex-direction: column;
  align-items: center;
  gap: 10px;
  color: var(--rs-text-secondary);
  text-align: center;
}

.dash-empty-title {
  font-size: 1.1rem;
  font-weight: 600;
  color: var(--rs-text-primary);
}

.dash-empty-sub {
  font-size: 0.875rem;
  margin-bottom: 8px;
}

.dash-card {
  cursor: pointer;
  transition: transform 0.15s ease, box-shadow 0.15s ease;
  height: 100%;
  display: flex;
  flex-direction: column;
}

.dash-card:hover {
  transform: translateY(-2px);
  box-shadow: 0 12px 28px rgba(var(--rs-ink-900-rgb), 0.1);
}

.dash-thumb {
  position: relative;
  height: 150px;
  padding: 18px;
  overflow: hidden;
}

.thumb-grid {
  display: grid;
  grid-template-columns: 1.4fr 1fr;
  grid-template-rows: 1fr 1fr;
  gap: 8px;
  height: 100%;
}

.thumb-chip {
  display: block;
  border-radius: 6px;
  background: var(--rs-dash-card-bg);
  border: 1px solid var(--rs-dash-card-border);
  box-shadow: 0 2px 8px rgba(var(--rs-ink-900-rgb), 0.08);
}

.thumb-chip.big {
  grid-row: span 2;
}

.thumb-badge {
  position: absolute;
  right: 10px;
  bottom: 10px;
  font-size: 10px;
  opacity: 0.9;
}

.dash-name {
  font-size: 1rem;
  font-weight: 600;
  color: var(--rs-text-primary);
  margin-bottom: 4px;
}

.dash-meta {
  font-size: 0.78rem;
  color: var(--rs-text-secondary);
  line-height: 1.6;
}

.dash-actions {
  margin-top: auto;
  padding: 0 8px 8px;
}
</style>
