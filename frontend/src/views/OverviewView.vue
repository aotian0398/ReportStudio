<template>
  <div class="rs-page">
    <div class="rs-page-header">
      <div>
        <h1 class="rs-page-title">{{ $t('概览') }}</h1>
        <p class="rs-page-subtitle">{{ $t('从 Excel 或数据库数据到可交付的 Word / PDF / PPTX 报告，一站式完成。') }}</p>
      </div>
      <div class="rs-page-actions">
        <v-btn variant="outlined" prepend-icon="mdi-refresh" :loading="loading" @click="load">{{ $t('刷新') }}</v-btn>
        <v-btn color="primary" prepend-icon="mdi-play-circle-outline" to="/generate">{{ $t('生成报告') }}</v-btn>
      </div>
    </div>

    <v-card class="dash-hero">
      <div class="dash-hero-content">
        <div class="dash-hero-copy">
          <h2 class="dash-hero-title">{{ $t('让数据自动长成一份专业报告') }}</h2>
          <p class="dash-hero-text"> {{ $t('配置 Excel / MySQL / SQLite 数据源与度量值，绑定 Word 模板标签与图表，一键生成可编辑 DOCX，并支持 PDF、HTML、PPTX 输出。') }} </p>
          <div class="d-flex ga-2 flex-wrap">
            <v-btn color="white" variant="flat" prepend-icon="mdi-rocket-launch-outline" to="/generate">{{ $t('开始生成') }}</v-btn>
            <v-btn variant="outlined" prepend-icon="mdi-database-cog-outline" to="/datasources">{{ $t('配置数据源') }}</v-btn>
          </div>
        </div>

        <div class="hero-visual">
          <img class="hero-shot" src="/hero-report.png" :alt="$t('导出的离线看板报告页面示例')" width="1280" height="700" fetchpriority="high" decoding="async" />
          <div class="hero-float-card">
            <v-icon icon="mdi-file-check-outline" size="20" />
            <div>
              <div class="float-value">{{ state?.reports?.length ?? 0 }} {{ $t('份') }}</div>
              <div class="float-label">{{ $t('已生成报告') }}</div>
            </div>
          </div>
        </div>
      </div>
    </v-card>

    <v-progress-linear v-if="loading" indeterminate color="primary" rounded />

    <template v-else>
      <v-row>
        <v-col v-for="card in stats" :key="card.label" cols="12" sm="6" lg="3">
          <v-card class="rs-stat-card">
            <v-card-text>
              <div>
                <div class="stat-value">{{ card.value }}</div>
                <div class="stat-label">{{ card.label }}</div>
                <div class="stat-hint">{{ card.hint }}</div>
              </div>
              <div class="stat-icon" :style="{ background: card.bg, color: card.color }">
                <v-icon :icon="card.icon" size="23" />
              </div>
            </v-card-text>
          </v-card>
        </v-col>
      </v-row>

      <v-row align="start">
        <v-col cols="12" lg="8">
          <v-card class="rs-list-card">
            <v-card-title class="rs-table-toolbar">
              <span>{{ $t('最近生成') }}</span>
              <div class="d-flex align-center ga-2">
                <span class="rs-count">{{ $t('共') }} <b>{{ state?.reports?.length ?? 0 }}</b> {{ $t('份') }}</span>
                <v-btn size="small" variant="text" color="primary" prepend-icon="mdi-plus" to="/generate">{{ $t('新建报告') }}</v-btn>
              </div>
            </v-card-title>
            <v-card-text>
              <div v-if="!state?.reports?.length" class="rs-empty">
                <div class="rs-empty-icon">
                  <v-icon icon="mdi-file-document-outline" size="30" />
                </div>
                <div class="rs-empty-title">{{ $t('还没有生成过报告') }}</div>
                <div class="rs-empty-text">{{ $t('选择一份模板并提交渲染任务，生成完成的文件会出现在这里。') }}</div>
                <v-btn class="mt-4" color="primary" prepend-icon="mdi-play-circle-outline" to="/generate">{{ $t('去生成第一份') }}</v-btn>
              </div>
              <v-table v-else density="compact">
                <thead>
                  <tr>
                    <th>{{ $t('文件') }}</th>
                    <th style="width: 170px">{{ $t('生成时间') }}</th>
                    <th style="width: 90px">{{ $t('格式') }}</th>
                    <th style="width: 90px" />
                  </tr>
                </thead>
                <tbody>
                  <tr v-for="report in state.reports" :key="report.name">
                    <td>
                      <div class="rs-file-cell">
                        <div class="rs-file-icon" :class="reportIconClass(report.name)">
                          <v-icon icon="mdi-file-word-outline" size="18" />
                        </div>
                        <div class="rs-file-meta">
                          <div class="rs-file-name" :title="report.name">{{ report.name }}</div>
                        </div>
                      </div>
                    </td>
                    <td class="text-medium-emphasis">{{ formatDateTime(report.time) }}</td>
                    <td>
                      <v-chip size="x-small" variant="tonal" :color="reportChipColor(report.name)">
                        {{ fileExtension(report.name) || 'FILE' }}
                      </v-chip>
                    </td>
                    <td>
                      <v-btn
                        :href="report.url"
                        target="_blank"
                        size="small"
                        variant="text"
                        color="primary"
                        icon="mdi-download"
                      />
                    </td>
                  </tr>
                </tbody>
              </v-table>
            </v-card-text>
          </v-card>
        </v-col>

        <v-col cols="12" lg="4">
          <v-card>
            <v-card-title>{{ $t('快捷入口') }}</v-card-title>
            <v-card-text>
              <div class="rs-quick-grid">
                <router-link v-for="item in quickLinks" :key="item.to" :to="item.to" class="rs-quick-item">
                  <v-icon :icon="item.icon" size="20" />
                  <div>
                    <div class="q-title">{{ item.title }}</div>
                    <div class="q-sub">{{ item.sub }}</div>
                  </div>
                </router-link>
              </div>
            </v-card-text>
          </v-card>

          <v-card class="mt-4">
            <v-card-title>{{ $t('工作流') }}</v-card-title>
            <v-card-text>
              <div v-for="(step, index) in steps" :key="step.title" class="rs-step">
                <div class="step-index">{{ index + 1 }}</div>
                <div>
                  <div class="text-body-2 font-weight-medium">{{ step.title }}</div>
                  <div class="text-caption rs-muted">{{ step.sub }}</div>
                </div>
              </div>
              <v-alert type="info" variant="tonal" density="compact" class="mt-3"> {{ $t('模板标签使用') }} <span class="font-mono">{{ metricTagExample }}</span>{{ $t('，表格使用') }} <span class="font-mono">{{ tableTagExample }}</span>。
                <router-link to="/help" class="help-inline-link">{{ $t('查看完整使用帮助') }}</router-link>
              </v-alert>
            </v-card-text>
          </v-card>
        </v-col>
      </v-row>
    </template>
  </div>
</template>

<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import { apiFetch } from '../lib/api'
import { fileExtension, formatDateTime } from '../lib/format'
import { t } from '../i18n'

const loading = ref(true)
const state = ref<any>(null)
const metricTagExample = '{{m:ID}}'
const tableTagExample = '{{#t:ID}}'

const quickLinks = computed(() => [
  { title: t('数据源'), sub: 'Excel / MySQL / SQLite', to: '/datasources', icon: 'mdi-database-outline' },
  { title: t('度量值'), sub: t('配置统计与派生指标'), to: '/metrics', icon: 'mdi-chart-box-outline' },
  { title: t('表格'), sub: t('复用筛选与分组结果'), to: '/tables', icon: 'mdi-table-large' },
  { title: t('模板'), sub: t('上传并扫描 Word 模板'), to: '/templates', icon: 'mdi-file-word-outline' },
])

const steps = computed(() => [
  { title: t('准备数据'), sub: t('上传 Excel，或连接 MySQL / SQLite。') },
  { title: t('定义度量'), sub: t('配置聚合、过滤、派生与 SQL 指标。') },
  { title: t('绑定模板'), sub: t('在 Word 中插入标签与图表占位。') },
  { title: t('生成下载'), sub: t('选择输出格式，任务完成后下载。') },
])

const stats = computed(() => [
  {
    label: t('数据源'),
    value: state.value?.datasources?.length ?? 0,
    hint: projectHint('datasources'),
    icon: 'mdi-database-outline',
    color: '#009688',
    bg: 'rgba(0, 150, 136, 0.11)',
  },
  {
    label: t('度量值'),
    value: state.value?.metrics?.length ?? 0,
    hint: metricHint.value,
    icon: 'mdi-chart-box-outline',
    color: '#409eff',
    bg: 'rgba(64, 158, 255, 0.11)',
  },
  {
    label: t('表格'),
    value: state.value?.tables?.length ?? 0,
    hint: t('可被模板复用的结果集'),
    icon: 'mdi-table-large',
    color: '#7c4dff',
    bg: 'rgba(124, 77, 255, 0.11)',
  },
  {
    label: t('报告模板'),
    value: state.value?.templates?.length ?? 0,
    hint: t('支持 DOCX / HTML / PPTX'),
    icon: 'mdi-file-word-outline',
    color: '#e6a23c',
    bg: 'rgba(230, 162, 60, 0.13)',
  },
])

const metricHint = computed(() => {
  const metrics = state.value?.metrics || []
  const derived = metrics.filter((m: any) => m.expression).length
  const sql = metrics.filter((m: any) => m.sql).length
  if (!metrics.length) return t('① 尚未配置')
  return t('{derived} 个派生 · {sql} 个 SQL', { derived, sql })
})

function projectHint(key: string) {
  const items = state.value?.[key] || []
  const projects = new Set(items.map((item: any) => item.project || '默认项目'))
  return projects.size ? t('{count} 个项目', { count: projects.size }) : t('尚未配置')
}

function reportChipColor(name: string) {
  const ext = fileExtension(name)
  if (ext === 'PDF') return 'error'
  if (ext === 'PPTX') return 'warning'
  if (ext === 'HTML') return 'info'
  return 'primary'
}

function reportIconClass(name: string) {
  const ext = fileExtension(name)
  if (ext === 'PDF') return 'orange'
  if (ext === 'PPTX') return 'purple'
  if (ext === 'HTML') return 'blue'
  return ''
}

async function load() {
  loading.value = true
  try {
    state.value = await apiFetch('/api/state')
  } catch (e) {
    console.error(e)
    state.value = null
  } finally {
    loading.value = false
  }
}

onMounted(load)
</script>

<style scoped>
.help-inline-link {
  margin-left: 8px;
  font-weight: 600;
  text-decoration: none;
}

.help-inline-link:hover {
  text-decoration: underline;
}
</style>
