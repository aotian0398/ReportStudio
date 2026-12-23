<template>
  <div class="rs-page">
    <div class="rs-page-header">
      <div>
        <h1 class="rs-page-title">{{ $t('查询诊断') }}</h1>
        <p class="rs-page-subtitle">{{ $t('查看当前租户正在执行与最近执行的 DuckDB 查询，取消耗时过长的查询。仅租户所有者或平台管理员可访问。') }}</p>
      </div>
      <div class="rs-page-actions">
        <v-switch
          v-model="autoRefresh"
          color="primary"
          density="compact"
          hide-details
          :label="$t('自动刷新')"
        />
        <v-btn variant="outlined" prepend-icon="mdi-refresh" :loading="loading" @click="load">{{ $t('刷新') }}</v-btn>
      </div>
    </div>

    <v-alert v-if="error" type="error" variant="tonal" class="mb-4">{{ error }}</v-alert>

    <v-row dense class="mb-2">
      <v-col cols="12" sm="4">
        <v-card variant="outlined" class="diag-stat">
          <div class="stat-label">{{ $t('DuckDB 内存上限') }}</div>
          <div class="stat-value">{{ config.memoryLimitMb > 0 ? `${config.memoryLimitMb} MB` : $t('不限制') }}</div>
        </v-card>
      </v-col>
      <v-col cols="12" sm="4">
        <v-card variant="outlined" class="diag-stat">
          <div class="stat-label">{{ $t('查询超时') }}</div>
          <div class="stat-value">{{ config.queryTimeoutSeconds > 0 ? `${config.queryTimeoutSeconds} ${$t('秒')}` : $t('不限制') }}</div>
        </v-card>
      </v-col>
      <v-col cols="12" sm="4">
        <v-card variant="outlined" class="diag-stat">
          <div class="stat-label">{{ $t('慢查询阈值') }}</div>
          <div class="stat-value">{{ config.slowThresholdMs > 0 ? `${config.slowThresholdMs} ms` : $t('未开启') }}</div>
        </v-card>
      </v-col>
    </v-row>

    <v-card class="rs-list-card mb-4">
      <v-card-title class="rs-table-toolbar">
        <span>{{ $t('正在执行的查询') }}</span>
        <v-chip size="x-small" variant="tonal" color="primary">{{ active.length }}</v-chip>
      </v-card-title>
      <v-card-text>
        <v-progress-linear v-if="loading" indeterminate color="primary" rounded />
        <v-alert v-else-if="!active.length" type="info" variant="tonal">
          {{ $t('当前没有正在执行的 DuckDB 查询。') }}
        </v-alert>
        <v-table v-else density="compact">
          <thead>
            <tr>
              <th style="width: 80px">{{ $t('ID') }}</th>
              <th>{{ $t('SQL') }}</th>
              <th style="width: 110px">{{ $t('已耗时') }}</th>
              <th style="width: 90px">{{ $t('操作') }}</th>
            </tr>
          </thead>
          <tbody>
            <tr v-for="row in active" :key="row.id">
              <td class="text-medium-emphasis">{{ row.id }}</td>
              <td><code class="diag-sql">{{ row.sql }}</code></td>
              <td class="text-medium-emphasis">{{ formatMs(row.elapsedMs) }}</td>
              <td>
                <v-btn
                  size="small"
                  variant="text"
                  color="error"
                  prepend-icon="mdi-stop-circle-outline"
                  :loading="cancellingId === row.id"
                  @click="cancel(row.id)"
                >{{ $t('取消') }}</v-btn>
              </td>
            </tr>
          </tbody>
        </v-table>
      </v-card-text>
    </v-card>

    <v-card class="rs-list-card">
      <v-card-title class="rs-table-toolbar">
        <span>{{ $t('最近查询') }}</span>
        <v-chip size="x-small" variant="tonal">{{ recent.length }}</v-chip>
      </v-card-title>
      <v-card-text>
        <v-alert v-if="!loading && !recent.length" type="info" variant="tonal">
          {{ $t('还没有查询记录。') }}
        </v-alert>
        <v-table v-else density="compact">
          <thead>
            <tr>
              <th style="width: 160px">{{ $t('时间') }}</th>
              <th>{{ $t('SQL') }}</th>
              <th style="width: 100px">{{ $t('耗时') }}</th>
              <th style="width: 80px">{{ $t('行数') }}</th>
              <th style="width: 90px">{{ $t('状态') }}</th>
            </tr>
          </thead>
          <tbody>
            <tr v-for="(row, i) in recent" :key="i">
              <td class="text-medium-emphasis">{{ formatTime(row.at) }}</td>
              <td>
                <code class="diag-sql">{{ row.sql }}</code>
                <div v-if="row.error" class="diag-error">{{ row.error }}</div>
              </td>
              <td class="text-medium-emphasis">{{ formatMs(row.elapsedMs) }}</td>
              <td class="text-medium-emphasis">{{ Number(row.rows || 0).toLocaleString() }}</td>
              <td>
                <v-chip size="x-small" variant="tonal" :color="row.failed ? 'error' : 'success'">
                  {{ row.failed ? $t('失败') : $t('成功') }}
                </v-chip>
              </td>
            </tr>
          </tbody>
        </v-table>
      </v-card-text>
    </v-card>
  </div>
</template>

<script setup lang="ts">
import { computed, onMounted, onUnmounted, ref, watch } from 'vue'
import { apiFetch } from '../lib/api'
import { locale, t } from '../i18n'

const loading = ref(true)
const error = ref('')
const data = ref<any>(null)
const autoRefresh = ref(false)
const cancellingId = ref<number | null>(null)
let timer: number | null = null

const active = computed<any[]>(() => data.value?.active || [])
const recent = computed<any[]>(() => data.value?.recent || [])
const config = computed(() => ({
  memoryLimitMb: Number(data.value?.memoryLimitMb || 0),
  queryTimeoutSeconds: Number(data.value?.queryTimeoutSeconds || 0),
  slowThresholdMs: Number(data.value?.slowThresholdMs || 0),
}))

function formatMs(value: any) {
  const ms = Number(value) || 0
  if (ms < 1000) return `${ms.toFixed(1)} ms`
  return `${(ms / 1000).toFixed(2)} s`
}

function formatTime(value: any) {
  if (!value) return '—'
  const date = new Date(value)
  if (Number.isNaN(date.getTime())) return String(value)
  return date.toLocaleString(locale.value === 'zh-CN' ? 'zh-CN' : 'en-US')
}

async function load(silent = false) {
  if (!silent) loading.value = true
  error.value = ''
  try {
    data.value = await apiFetch<any>('/api/diagnostics/queries')
  } catch (e: any) {
    if (!silent) error.value = e?.message || t('加载查询诊断失败')
  } finally {
    if (!silent) loading.value = false
  }
}

async function cancel(id: number) {
  cancellingId.value = id
  error.value = ''
  try {
    await apiFetch(`/api/diagnostics/queries/${id}/cancel`, { method: 'POST' })
    await load(true)
  } catch (e: any) {
    error.value = e?.message || t('取消查询失败')
  } finally {
    cancellingId.value = null
  }
}

function stopTimer() {
  if (timer !== null) {
    window.clearInterval(timer)
    timer = null
  }
}

watch(autoRefresh, (on) => {
  stopTimer()
  if (on) {
    timer = window.setInterval(() => {
      if (!cancellingId.value) load(true)
    }, 5000)
  }
})

onMounted(() => load())
onUnmounted(stopTimer)
</script>

<style scoped>
.diag-stat {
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

.diag-sql {
  display: block;
  max-height: 100px;
  overflow: auto;
  white-space: pre-wrap;
  word-break: break-word;
  font-size: 12px;
}

.diag-error {
  margin-top: 4px;
  color: rgb(var(--v-theme-error));
  font-size: 12px;
  white-space: pre-wrap;
  word-break: break-word;
}
</style>
