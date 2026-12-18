<template>
  <div class="rs-page">
    <div class="rs-page-header">
      <div>
        <h1 class="rs-page-title">{{ $t('模板') }}</h1>
        <p class="rs-page-subtitle">{{ $t('上传 DOCX / HTML / PPTX 模板，管理项目归属并扫描模板标签。') }}</p>
      </div>
      <div class="rs-page-actions">
        <input ref="fileRef" type="file" accept=".docx,.html,.htm,.pptx" style="display: none" @change="onFileSelected" />
        <v-btn variant="outlined" prepend-icon="mdi-refresh" :loading="loading" @click="load">{{ $t('刷新') }}</v-btn>
        <v-select
          v-model="uploadProject"
          :items="projectChoices"
          :label="$t('上传到项目')"
          density="compact"
          variant="outlined"
          hide-details
          prepend-inner-icon="mdi-folder-outline"
          class="rs-filter-select"
          style="max-width: 200px"
        />
        <v-btn color="primary" prepend-icon="mdi-upload" :loading="uploading" @click="pickFile">{{ $t('上传模板') }}</v-btn>
      </div>
    </div>

    <div class="rs-search-card">
      <div class="rs-search-row">
        <v-select
          v-model="projectFilter"
          :items="filterOptions" :item-title="projectFilterTitle"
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
          :label="$t('搜索模板')"
          :placeholder="$t('名称或 ID')"
          density="compact"
          variant="outlined"
          hide-details
          clearable
          prepend-inner-icon="mdi-magnify"
          class="rs-search-input"
        />
        <v-spacer />
        <span class="rs-count">{{ $t('共') }} <b>{{ filteredTemplates.length }}</b> {{ $t('个模板') }}</span>
      </div>
    </div>

    <v-card class="rs-list-card">
      <v-card-title class="rs-table-toolbar">
        <span>{{ $t('模板列表') }}</span>
        <v-btn size="small" color="primary" variant="flat" prepend-icon="mdi-upload" :loading="uploading" @click="pickFile"> {{ $t('上传模板') }} </v-btn>
      </v-card-title>
      <v-card-text>
        <v-progress-linear v-if="loading" indeterminate color="primary" rounded />
        <v-alert v-else-if="error" type="error" variant="tonal" class="ma-4">{{ error }}</v-alert>
        <div v-else-if="!filteredTemplates.length" class="rs-empty">
          <div class="rs-empty-icon">
            <v-icon icon="mdi-file-word-plus-outline" size="30" />
          </div>
          <div class="rs-empty-title">{{ keyword || projectFilter !== '全部项目' ? $t('没有匹配的模板') : $t('还没有模板') }}</div>
          <div class="rs-empty-text">{{ $t('上传一份带') }} {{ tagExample }} {{ $t('标签的 Word 模板，即可开始生成报告。') }}</div>
          <v-btn class="mt-4" color="primary" prepend-icon="mdi-upload" @click="pickFile"> {{ $t('上传模板') }}{{ uploadProject ? $t('到「{project}」', { project: uploadProject }) : '' }}
          </v-btn>
        </div>
        <v-table v-else>
          <thead>
            <tr>
              <th style="min-width: 260px">{{ $t('模板') }}</th>
              <th style="width: 180px">{{ $t('项目') }}</th>
              <th style="width: 110px">{{ $t('大小') }}</th>
              <th style="width: 160px">{{ $t('上传时间') }}</th>
              <th style="width: 210px">{{ $t('操作') }}</th>
            </tr>
          </thead>
          <tbody>
            <tr v-for="t in filteredTemplates" :key="t.id">
              <td>
                <div class="rs-name-cell">
                  <div class="rs-file-icon blue">
                    <v-icon :icon="templateIcon(t)" size="18" />
                  </div>
                  <div style="min-width: 0">
                    <div class="name">{{ t.name }}</div>
                    <div class="sub"><span class="rs-code">{{ t.id }}</span></div>
                  </div>
                </div>
              </td>
              <td>
                <div class="d-flex align-center ga-2">
                  <v-menu location="bottom start" offset="4">
                    <template #activator="{ props }">
                      <v-chip
                        v-bind="props"
                        size="small"
                        variant="tonal"
                        color="primary"
                        append-icon="mdi-chevron-down"
                        class="cursor-pointer"
                      >
                        {{ t.project || '默认项目' }}
                      </v-chip>
                    </template>
                    <v-list density="compact" min-width="180">
                      <v-list-item
                        v-for="p in projectOptions"
                        :key="p"
                        :title="p"
                        :active="p === (t.project || '默认项目')"
                        @click="changeProject(t, p)"
                      />
                    </v-list>
                  </v-menu>
                  <v-progress-circular v-if="updatingId === t.id" size="15" width="2" indeterminate color="primary" />
                </div>
              </td>
              <td class="text-medium-emphasis text-no-wrap">{{ formatBytes(t.size) }}</td>
              <td class="text-medium-emphasis text-no-wrap">{{ formatDateTime(t.uploadedAt) }}</td>
              <td>
                <div class="rs-row-actions">
                  <v-btn size="small" variant="text" icon="mdi-folder-outline" :title="$t('移动到文件夹')" @click="askFolder(t)" />
                  <v-btn
                    size="small"
                    variant="text"
                    prepend-icon="mdi-download"
                    :href="`/api/templates/${t.id}/download`"
                    target="_blank"
                  > {{ $t('下载') }} </v-btn>
                  <v-btn size="small" variant="text" prepend-icon="mdi-text-search" :loading="scanningId === t.id" @click="scan(t)"> {{ $t('扫描') }} </v-btn>
                  <v-btn size="small" variant="text" color="error" icon="mdi-delete-outline" @click="remove(t)" />
                </div>
              </td>
            </tr>
          </tbody>
        </v-table>
      </v-card-text>
    </v-card>

    <v-dialog v-model="scanOpen" max-width="1180" scrollable>
      <v-card>
        <v-card-title>
          <div class="dialog-title-row">
            <div> {{ $t('模板扫描结果') }} <div class="dialog-subtitle">{{ scanTitle }}</div>
            </div>
            <v-btn variant="text" icon="mdi-close" size="small" @click="scanOpen = false" />
          </div>
        </v-card-title>
        <v-card-text>
          <v-alert v-if="scanError" type="error" variant="tonal">{{ scanError }}</v-alert>
          <div v-else-if="scanParsed">
            <div v-if="scanTableRows.length" class="mb-4">
              <div class="rs-section-title">{{ $t('扫描结果（表格）') }}</div>
              <div style="overflow: auto">
                <v-table density="compact">
                  <thead>
                    <tr>
                      <th v-for="h in scanTableHeaders" :key="h">{{ h }}</th>
                      <th style="width: 180px">{{ $t('试算结果') }}</th>
                    </tr>
                  </thead>
                  <tbody>
                    <tr v-for="(row, i) in scanTableRows" :key="i">
                      <td v-for="h in scanTableHeaders" :key="h">{{ formatCell(row[h]) }}</td>
                      <td>
                        <template v-if="getMetricIdForRow(row)">
                          <template v-if="scanMetricResults[getMetricIdForRow(row)!]">
                            <v-alert
                              v-if="scanMetricResults[getMetricIdForRow(row)!].__error"
                              type="error"
                              variant="tonal"
                              density="compact"
                              class="py-1"
                            >
                              {{ scanMetricResults[getMetricIdForRow(row)!].__error }}
                            </v-alert>
                            <template v-else-if="scanMetricResults[getMetricIdForRow(row)!].isSeries">
                              <v-btn size="x-small" variant="text" color="primary" @click="openScanSeries(getMetricIdForRow(row)!)"> {{ $t('序列(') }}{{ (scanMetricResults[getMetricIdForRow(row)!].series?.categories || []).length }}{{ $t(') 查看') }} </v-btn>
                            </template>
                            <template v-else>
                              {{ scanMetricResults[getMetricIdForRow(row)!].display ?? scanMetricResults[getMetricIdForRow(row)!].value }}
                            </template>
                          </template>
                          <v-btn
                            v-else
                            size="x-small"
                            variant="text"
                            :loading="scanMetricTesting === getMetricIdForRow(row)"
                            @click="testMetricFromScan(getMetricIdForRow(row)!)"
                          > {{ $t('试算') }} </v-btn>
                        </template>
                        <span v-else class="rs-muted">{{ $t('暂无') }}</span>
                      </td>
                    </tr>
                  </tbody>
                </v-table>
              </div>
            </div>

            <div v-if="foundMetricIds.length" class="mt-4">
              <div class="d-flex align-center ga-2 mb-2 flex-wrap">
                <div class="rs-section-title" style="margin: 0">{{ $t('关联度量试算') }}</div>
                <v-btn size="small" variant="outlined" prepend-icon="mdi-play-outline" :loading="testingAll" @click="testAllMetricsFromScan"> {{ $t('试算全部') }} </v-btn>
              </div>
              <v-card v-for="mid in foundMetricIds" :key="mid" variant="outlined" class="mb-2">
                <v-card-text>
                  <div class="d-flex align-center ga-2 flex-wrap mb-2">
                    <span class="font-weight-medium">{{ mid }}</span>
                    <v-btn size="small" variant="outlined" :loading="scanMetricTesting === mid" @click="testMetricFromScan(mid)"> {{ $t('试算') }} </v-btn>
                  </div>
                  <div v-if="scanMetricResults[mid]">
                    <v-alert v-if="scanMetricResults[mid].__error" type="error" variant="tonal" density="compact">
                      {{ scanMetricResults[mid].__error }}
                    </v-alert>
                    <div v-else-if="scanMetricResults[mid].isSeries && scanMetricResults[mid].series">
                      <div class="text-body-2 rs-muted">{{ metricDisplayText(scanMetricResults[mid].display) || $t('序列结果') }}</div>
                      <v-table density="compact" class="mt-1">
                        <thead>
                          <tr>
                            <th>{{ $t('分类') }}</th>
                            <th>{{ $t('值') }}</th>
                          </tr>
                        </thead>
                        <tbody>
                          <tr v-for="(cat, i) in (scanMetricResults[mid].series.categories || []).slice(0, 10)" :key="i">
                            <td>{{ cat }}</td>
                            <td>{{ (scanMetricResults[mid].series.values || [])[i] }}</td>
                          </tr>
                        </tbody>
                      </v-table>
                    </div>
                    <div v-else class="text-body-2">
                      <span class="rs-muted">{{ $t('结果：') }}</span>{{ scanMetricResults[mid].display ?? scanMetricResults[mid].value }}
                    </div>
                  </div>
                </v-card-text>
              </v-card>
            </div>

            <details class="mt-4">
              <summary class="text-body-2 rs-muted cursor-pointer">{{ $t('查看原始 JSON') }}</summary>
              <pre class="code-block mt-2">{{ scanText }}</pre>
            </details>
          </div>
          <pre v-else class="code-block">{{ scanText }}</pre>
        </v-card-text>
        <v-card-actions>
          <v-spacer />
          <v-btn variant="text" @click="scanOpen = false">{{ $t('关闭') }}</v-btn>
        </v-card-actions>
      </v-card>
    </v-dialog>

    <v-dialog v-model="scanSeriesModalOpen" max-width="600">
      <v-card>
        <v-card-title>
          <div class="dialog-title-row">
            <div> {{ $t('序列结果') }} <div class="dialog-subtitle">{{ scanSeriesTitle }}</div>
            </div>
            <v-btn variant="text" icon="mdi-close" size="small" @click="scanSeriesModalOpen = false" />
          </div>
        </v-card-title>
        <v-card-text>
          <v-table v-if="scanSeriesData" density="compact">
            <thead>
              <tr>
                <th>{{ $t('分类') }}</th>
                <th>{{ $t('值') }}</th>
              </tr>
            </thead>
            <tbody>
              <tr v-for="(cat, i) in scanSeriesData.categories || []" :key="i">
                <td>{{ cat }}</td>
                <td>{{ (scanSeriesData.values || [])[i] }}</td>
              </tr>
            </tbody>
          </v-table>
        </v-card-text>
        <v-card-actions>
          <v-spacer />
          <v-btn variant="text" @click="scanSeriesModalOpen = false">{{ $t('关闭') }}</v-btn>
        </v-card-actions>
      </v-card>
    </v-dialog>

    <FolderMoveDialog
      v-model="folderDialog"
      kind="template"
      :item="folderTarget"
      :folders="folderOptions"
      @moved="load"
    />
  </div>
</template>

<script setup lang="ts">
import { computed, onMounted, ref, watch } from 'vue'
import { apiFetch } from '../lib/api'
import { projectFilterTitle, useProjectFilter } from '../lib/projectFilter'
import { foldersFor, inFolder, loadFolders, useFolderFilter } from '../lib/folders'
import FolderMoveDialog from '../components/FolderMoveDialog.vue'
import { fileExtension, formatBytes, formatDateTime } from '../lib/format'
import { locale, t as tr } from '../i18n'
import { metricDisplayText } from '../lib/format'

const loading = ref(true)
const error = ref('')
const tagExample = '{{m:ID}}'
const templates = ref<any[]>([])
const metrics = ref<any[]>([])
const { projectFilter, projectOptions: filterOptions, projectChoices, setProjectNames, onProjectChange } =
  useProjectFilter()

/// Target project of the next upload: the project currently being viewed.
const uploadProject = ref('默认项目')
watch(
  () => projectFilter.value,
  (value: string) => {
    if (value && value !== '全部项目') uploadProject.value = value
  },
  { immediate: true },
)
const { folderFilter } = useFolderFilter()

const folderDialog = ref(false)
const folderTarget = ref<any>(null)
const folderOptions = computed(() => foldersFor('template', projectFilter.value))

function askFolder(item: any) {
  folderTarget.value = item
  folderDialog.value = true
}
const keyword = ref('')
const uploading = ref(false)
const scanningId = ref<string | null>(null)
const updatingId = ref<string | null>(null)
const fileRef = ref<HTMLInputElement | null>(null)

const scanOpen = ref(false)
const scanTitle = ref('')
const scanError = ref('')
const scanText = ref('')
const scanParsed = ref<any>(null)

/// Projects offered by the per-template quick switch (without the "全部项目" entry).
const projectOptions = computed(() => filterOptions.value.filter((name) => name !== '全部项目'))

const filteredTemplates = computed(() => {
  let items = templates.value
  if (projectFilter.value !== '全部项目') {
    items = items.filter((t) => (t.project || '默认项目') === projectFilter.value)
  }
  if (folderFilter.value && folderFilter.value !== '全部分组') {
    items = items.filter((t) => inFolder(t, folderFilter.value))
  }
  const query = keyword.value.trim().toLowerCase()
  if (query) {
    items = items.filter((t) =>
      [t.name, t.id, t.fileName].some((value) => String(value || '').toLowerCase().includes(query)),
    )
  }
  return items
})

const scanTableHeaders = computed(() => {
  const p = scanParsed.value
  if (!p) return []
  const arr = Array.isArray(p) ? p : p.tags || p.foundTags || p.items || p.results || p.placeholders || null
  if (Array.isArray(arr) && arr.length > 0 && typeof arr[0] === 'object') {
    const keys = new Set<string>()
    arr.forEach((r: any) => Object.keys(r || {}).forEach((k) => keys.add(k)))
    return Array.from(keys)
  }
  return []
})

const scanTableRows = computed(() => {
  const p = scanParsed.value
  if (!p) return []
  const arr = Array.isArray(p) ? p : p.tags || p.foundTags || p.items || p.results || p.placeholders || null
  if (Array.isArray(arr)) return arr
  return []
})

const foundMetricIds = computed(() => {
  const ids = new Set<string>()
  const metricIdSet = new Set(metrics.value.map((m) => m.id))
  const scanForIds = (obj: any) => {
    if (!obj || typeof obj !== 'object') {
      if (typeof obj === 'string' && metricIdSet.has(obj)) ids.add(obj)
      return
    }
    if (Array.isArray(obj)) {
      obj.forEach(scanForIds)
      return
    }
    for (const v of Object.values(obj)) {
      if (typeof v === 'string' && metricIdSet.has(v)) ids.add(v)
      else if (typeof v === 'object') scanForIds(v)
    }
  }
  scanForIds(scanParsed.value)
  return Array.from(ids)
})

function getMetricIdForRow(row: any): string | null {
  const metricIdSet = new Set(metrics.value.map((m) => m.id))
  const check = (v: any): string | null => {
    if (typeof v === 'string' && metricIdSet.has(v)) return v
    if (v && typeof v === 'object') {
      for (const val of Object.values(v)) {
        const found = check(val)
        if (found) return found
      }
    }
    return null
  }
  return check(row)
}

function openScanSeries(mid: string) {
  const res = scanMetricResults.value[mid]
  if (res && res.series) {
    scanSeriesTitle.value = mid
    scanSeriesData.value = res.series
    scanSeriesModalOpen.value = true
  }
}

const scanMetricResults = ref<Record<string, any>>({})
const scanMetricTesting = ref<string | null>(null)
const testingAll = ref(false)
const scanSeriesModalOpen = ref(false)
const scanSeriesTitle = ref('')
const scanSeriesData = ref<any>(null)

async function testMetricFromScan(metricId: string) {
  const m = metrics.value.find((x) => x.id === metricId)
  if (!m) return
  scanMetricTesting.value = metricId
  try {
    const res = await apiFetch('/api/metrics/test', {
      method: 'POST',
      body: JSON.stringify({ metric: m, params: {} }),
    })
    scanMetricResults.value = { ...scanMetricResults.value, [metricId]: res }
  } catch (e: any) {
    scanMetricResults.value = { ...scanMetricResults.value, [metricId]: { __error: e?.message || tr('试算失败') } }
  } finally {
    scanMetricTesting.value = null
  }
}

async function testAllMetricsFromScan() {
  testingAll.value = true
  for (const mid of foundMetricIds.value) {
    await testMetricFromScan(mid)
  }
  testingAll.value = false
}

function formatCell(v: any) {
  if (v === null || v === undefined) return ''
  if (typeof v === 'object') return JSON.stringify(v)
  return String(v)
}

function templateIcon(t: any) {
  const ext = fileExtension(t.fileName || t.name)
  if (ext === 'PPTX') return 'mdi-file-powerpoint-outline'
  if (ext === 'HTML' || ext === 'HTM') return 'mdi-language-html5'
  return 'mdi-file-word-outline'
}

async function load() {
  loading.value = true
  error.value = ''
  try {
    const s = await apiFetch<any>('/api/state')
    templates.value = s.templates || []
    metrics.value = s.metrics || []
    setProjectNames([
      ...(s.projects || []).map((project: any) => project?.name ?? project),
      ...(s.datasources || []).map((source: any) => source.project || '默认项目'),
      ...(s.metrics || []).map((metric: any) => metric.project || '默认项目'),
      ...(s.templates || []).map((template: any) => template.project || '默认项目'),
    ])
  } catch (e: any) {
    error.value = e?.message || tr('加载失败')
  } finally {
    loading.value = false
  }
  void loadFolders()
}

function pickFile() {
  fileRef.value?.click()
}

async function onFileSelected(e: Event) {
  const input = e.target as HTMLInputElement
  const file = input.files?.[0]
  if (!file) return
  uploading.value = true
  try {
    const fd = new FormData()
    fd.append('file', file)
    fd.append('project', uploadProject.value || '默认项目')
    const res = await fetch('/api/templates/upload', {
      method: 'POST',
      body: fd,
      credentials: 'include',
      headers: { 'Accept-Language': locale.value },
    })
    const text = await res.text()
    let data: any = null
    try {
      data = text ? JSON.parse(text) : null
    } catch {
      data = text
    }
    if (!res.ok) throw new Error((data && (data.error || data.message)) || tr('上传失败: {status}', { status: res.status }))
    await load()
    alert(tr('上传成功'))
  } catch (e: any) {
    alert(e?.message || tr('上传失败'))
  } finally {
    uploading.value = false
    if (input) input.value = ''
  }
}

async function scan(t: any) {
  scanningId.value = t.id
  scanTitle.value = t.name
  scanError.value = ''
  scanText.value = ''
  scanParsed.value = null
  scanMetricResults.value = {}
  testingAll.value = false
  scanOpen.value = true
  try {
    const res = await apiFetch<any>(`/api/templates/${encodeURIComponent(t.id)}/scan`, { method: 'POST' })
    scanText.value = JSON.stringify(res, null, 2)
    scanParsed.value = res
  } catch (e: any) {
    scanError.value = e?.message || tr('扫描失败')
  } finally {
    scanningId.value = null
  }
}

async function changeProject(t: any, newProject: string) {
  if (!newProject || newProject === (t.project || '默认项目')) return
  updatingId.value = t.id
  try {
    await apiFetch(`/api/templates/${encodeURIComponent(t.id)}`, {
      method: 'POST',
      body: JSON.stringify({ project: newProject }),
    })
    await load()
  } catch (e: any) {
    alert(e?.message || tr('修改项目失败'))
  } finally {
    updatingId.value = null
  }
}

async function remove(t: any) {
  if (!confirm(tr('删除模板「{name}」？', { name: t.name }))) return
  try {
    await apiFetch(`/api/templates/${encodeURIComponent(t.id)}`, { method: 'DELETE' })
    await load()
  } catch (e: any) {
    alert(e?.message || tr('删除失败'))
  }
}

onMounted(load)
</script>
