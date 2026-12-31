<template>
  <div class="rs-page">
    <div class="rs-page-header">
      <div>
        <h1 class="rs-page-title">{{ $t('抽取缓存') }}</h1>
        <p class="rs-page-subtitle">{{ $t('数据库来源的 Parquet 列式抽取缓存；表格下推、表达式计算和多源 JOIN 会复用这里的文件。删除后下次访问会按当时参数重新生成。') }}</p>
      </div>
      <div class="rs-page-actions">
        <v-btn variant="outlined" prepend-icon="mdi-refresh" :loading="loading" @click="load">{{ $t('刷新列表') }}</v-btn>
        <v-btn v-if="auth.canManageDatasources" color="primary" variant="flat" prepend-icon="mdi-lightning-bolt-outline" :loading="prewarming" @click="prewarm">{{ $t('预热全部') }}</v-btn>
      </div>
    </div>

    <v-alert v-if="error" type="error" variant="tonal" class="mb-4">{{ error }}</v-alert>
    <v-alert v-if="notice" type="success" variant="tonal" closable class="mb-4" @click:close="notice = ''">{{ notice }}</v-alert>

    <v-row dense class="mb-2">
      <v-col cols="12" sm="4">
        <v-card variant="outlined" class="extract-stat">
          <div class="stat-label">{{ $t('缓存数量') }}</div>
          <div class="stat-value">{{ items.length }}</div>
        </v-card>
      </v-col>
      <v-col cols="12" sm="4">
        <v-card variant="outlined" class="extract-stat">
          <div class="stat-label">{{ $t('总占用') }}</div>
          <div class="stat-value">{{ formatBytes(totalBytes) }}</div>
        </v-card>
      </v-col>
      <v-col cols="12" sm="4">
        <v-card variant="outlined" class="extract-stat">
          <div class="stat-label">{{ $t('租户配额') }}</div>
          <div class="stat-value">{{ quotaBytes > 0 ? formatBytes(quotaBytes) : $t('未设置') }}</div>
        </v-card>
      </v-col>
    </v-row>

    <div class="rs-search-card">
      <div class="rs-search-row">
        <v-select
          v-model="projectFilter"
          :items="projectOptions"
          :label="$t('按项目筛选')"
          density="compact"
          variant="outlined"
          hide-details
          prepend-inner-icon="mdi-folder-outline"
          class="rs-filter-select"
        />
        <v-text-field
          v-model="keyword"
          :label="$t('搜索来源或缓存 key')"
          density="compact"
          variant="outlined"
          hide-details
          clearable
          prepend-inner-icon="mdi-magnify"
          class="rs-search-input"
        />
        <v-spacer />
        <span class="rs-count">{{ $t('共') }} <b>{{ filtered.length }}</b> {{ $t('条缓存') }}</span>
      </div>
    </div>

    <v-card class="rs-list-card">
      <v-card-title class="rs-table-toolbar">
        <span>{{ $t('Parquet 抽取列表') }}</span>
      </v-card-title>
      <v-card-text>
        <v-progress-linear v-if="loading" indeterminate color="primary" rounded />
        <v-alert v-else-if="!filtered.length" type="info" variant="tonal">
          {{ $t('还没有抽取缓存。打开使用数据库数据源的表格或报告后，首次访问会自动生成。') }}
        </v-alert>
        <v-table v-else>
          <thead>
            <tr>
              <th style="min-width: 230px">{{ $t('来源') }}</th>
              <th style="width: 110px">{{ $t('项目') }}</th>
              <th style="width: 100px">{{ $t('行数') }}</th>
              <th style="width: 100px">{{ $t('占用') }}</th>
              <th style="width: 80px">{{ $t('列数') }}</th>
              <th style="width: 160px">{{ $t('创建时间') }}</th>
              <th style="width: 190px">{{ $t('操作') }}</th>
            </tr>
          </thead>
          <tbody>
            <tr v-for="item in filtered" :key="item.key">
              <td>
                <div class="rs-name-cell">
                  <div class="rs-file-icon teal">
                    <v-icon icon="mdi-database-outline" size="18" />
                  </div>
                  <div style="min-width: 0">
                    <div class="name">{{ item.sourceName || item.sourceId || $t('未知来源') }}</div>
                    <div class="sub"><span class="rs-code">{{ item.key }}</span></div>
                    <div class="sub">{{ item.sourceId || '—' }}</div>
                    <div v-if="item.incrementalColumn" class="sub">
                      {{ $t('增量列：{column}，水位 {watermark}，分区 {parts} 个', {
                        column: item.incrementalColumn,
                        watermark: item.watermark || '—',
                        parts: item.parts || 0,
                      }) }}
                    </div>
                  </div>
                </div>
              </td>
              <td class="text-medium-emphasis">{{ item.project || '默认项目' }}</td>
              <td class="text-medium-emphasis">{{ Number(item.rowCount || 0).toLocaleString() }}</td>
              <td class="text-medium-emphasis">{{ formatBytes(item.bytes) }}</td>
              <td class="text-medium-emphasis">{{ (item.columns || []).length }}</td>
              <td class="text-medium-emphasis">{{ formatTime(item.createdAt) }}</td>
              <td>
                <div class="rs-row-actions">
                  <v-btn
                    v-if="auth.canManageDatasources"
                    size="small"
                    variant="text"
                    prepend-icon="mdi-refresh"
                    :disabled="!item.sourceExists || !item.sourceSupported || busyKey === item.key"
                    :loading="busyKey === item.key"
                    :title="item.sourceSupported ? $t('按默认参数重新生成') : $t('该数据源不支持抽取')"
                    @click="refresh(item)"
                  >{{ $t('重建') }}</v-btn>
                  <v-btn
                    v-if="auth.canManageDatasources"
                    size="small"
                    variant="text"
                    color="error"
                    prepend-icon="mdi-delete-outline"
                    :disabled="busyKey === item.key"
                    @click="remove(item)"
                  >{{ $t('删除') }}</v-btn>
                </div>
              </td>
            </tr>
          </tbody>
        </v-table>
      </v-card-text>
    </v-card>
  </div>
</template>

<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import { apiFetch } from '../lib/api'
import { locale, t } from '../i18n'
import { useAuthStore } from '../stores/auth'

const auth = useAuthStore()
const loading = ref(true)
const error = ref('')
const notice = ref('')
const items = ref<any[]>([])
const totalBytes = ref(0)
const quotaBytes = ref(0)
const projectFilter = ref('全部项目')
const keyword = ref('')
const busyKey = ref('')
const prewarming = ref(false)
const projects = ref<string[]>([])

const projectOptions = computed(() => ['全部项目', ...projects.value])

const filtered = computed(() => {
  let list = items.value
  if (projectFilter.value !== '全部项目') {
    list = list.filter((item: any) => (item.project || '默认项目') === projectFilter.value)
  }
  const query = keyword.value.trim().toLowerCase()
  if (query) {
    list = list.filter((item: any) =>
      [item.key, item.sourceId, item.sourceName, item.project].some((value) =>
        String(value || '').toLowerCase().includes(query),
      ),
    )
  }
  return list
})

function formatBytes(value: number) {
  const bytes = Number(value) || 0
  if (bytes < 1024) return `${bytes} B`
  if (bytes < 1024 * 1024) return `${(bytes / 1024).toFixed(1)} KB`
  if (bytes < 1024 * 1024 * 1024) return `${(bytes / 1024 / 1024).toFixed(1)} MB`
  return `${(bytes / 1024 / 1024 / 1024).toFixed(2)} GB`
}

function formatTime(value: any) {
  if (!value) return '—'
  const date = new Date(value)
  if (Number.isNaN(date.getTime())) return String(value)
  return date.toLocaleString(locale.value === 'zh-CN' ? 'zh-CN' : 'en-US')
}

async function load() {
  loading.value = true
  error.value = ''
  try {
    const data = await apiFetch<any>('/api/extracts')
    items.value = data?.items || []
    totalBytes.value = Number(data?.totalBytes || 0)
    quotaBytes.value = Number(data?.quotaBytes || 0)
    const names = new Set<string>()
    for (const item of items.value) names.add(item.project || '默认项目')
    if (!items.value.length) {
      try {
        const state = await apiFetch<any>('/api/state')
        for (const project of state.projects || []) names.add(project.name || project)
      } catch {
        // The list still works without project names.
      }
    }
    projects.value = Array.from(names).sort((a, b) => a.localeCompare(b, 'zh-CN'))
  } catch (e: any) {
    error.value = e?.message || t('加载抽取缓存失败')
  } finally {
    loading.value = false
  }
}

async function prewarm() {
  prewarming.value = true
  error.value = ''
  notice.value = ''
  try {
    const result = await apiFetch<any>('/api/extracts/prewarm', {
      method: 'POST',
      body: JSON.stringify({
        project: projectFilter.value !== '全部项目' ? projectFilter.value : null,
        refresh: false,
      }),
    })
    notice.value = t('预热完成：成功 {ok} 个，跳过 {skipped} 个，失败 {failed} 个', {
      ok: Number(result?.succeeded || 0),
      skipped: Number(result?.skipped || 0),
      failed: Number(result?.failed || 0),
    })
    await load()
  } catch (e: any) {
    error.value = e?.message || t('预热抽取失败')
  } finally {
    prewarming.value = false
  }
}

async function refresh(item: any) {
  if (!item?.sourceId) return
  busyKey.value = item.key
  error.value = ''
  notice.value = ''
  try {
    const result = await apiFetch<any>(`/api/extracts/refresh/${encodeURIComponent(item.sourceId)}`, {
      method: 'POST',
      body: JSON.stringify({ params: {} }),
    })
    notice.value = t('已重建抽取：{rows} 行，{size}', {
      rows: Number(result?.rowCount || 0).toLocaleString(),
      size: formatBytes(result?.bytes || 0),
    })
    await load()
  } catch (e: any) {
    error.value = e?.message || t('重建抽取失败')
  } finally {
    busyKey.value = ''
  }
}

async function remove(item: any) {
  if (!item?.key) return
  if (!confirm(t('删除抽取缓存「{key}」？下次访问该来源时会重新生成。', { key: item.key }))) return
  busyKey.value = item.key
  error.value = ''
  notice.value = ''
  try {
    await apiFetch(`/api/extracts/${encodeURIComponent(item.key)}`, { method: 'DELETE' })
    notice.value = t('已删除抽取缓存')
    await load()
  } catch (e: any) {
    error.value = e?.message || t('删除抽取缓存失败')
  } finally {
    busyKey.value = ''
  }
}

onMounted(load)
</script>

<style scoped>
.extract-stat {
  padding: 12px 16px;
}

.stat-label {
  font-size: 12px;
  color: var(--rs-text-secondary);
}

.stat-value {
  margin-top: 4px;
  font-size: 20px;
  font-weight: 600;
  color: var(--rs-text-primary);
}
</style>
