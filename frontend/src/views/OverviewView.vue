<template>
  <div class="rs-page">
    <div class="rs-page-header">
      <div>
        <h1 class="rs-page-title">概览</h1>
        <p class="rs-page-subtitle">从 Excel 或数据库数据到可交付的 Word / PDF / PPTX 报告，一站式完成。</p>
      </div>
      <div class="rs-page-actions">
        <v-btn variant="outlined" prepend-icon="mdi-refresh" :loading="loading" @click="load">刷新</v-btn>
        <v-btn color="primary" prepend-icon="mdi-play-circle-outline" to="/generate">生成报告</v-btn>
      </div>
    </div>

    <v-card class="dash-hero">
      <div class="dash-hero-content">
        <div class="dash-hero-copy">
          <div class="dash-hero-eyebrow">REPORT STUDIO</div>
          <h2 class="dash-hero-title">让数据自动长成一份专业报告</h2>
          <p class="dash-hero-text">
            配置 Excel / MySQL / SQLite 数据源与度量值，绑定 Word 模板标签与图表，一键生成可编辑 DOCX，并支持 PDF、HTML、PPTX 输出。
          </p>
          <div class="d-flex ga-2 flex-wrap">
            <v-btn color="white" variant="flat" prepend-icon="mdi-rocket-launch-outline" to="/generate">开始生成</v-btn>
            <v-btn variant="outlined" prepend-icon="mdi-database-cog-outline" to="/datasources">配置数据源</v-btn>
          </div>
        </div>

        <div class="hero-visual" aria-hidden="true">
          <div class="hero-window">
            <div class="hero-window-top"><i /><i /><i /></div>
            <div class="hero-window-line" />
            <div class="hero-window-line short" />
            <div class="hero-bars">
              <span style="height: 36%" />
              <span style="height: 62%" />
              <span style="height: 48%" />
              <span style="height: 82%" />
              <span style="height: 68%" />
              <span style="height: 94%" />
            </div>
          </div>
          <div class="hero-float-card">
            <v-icon icon="mdi-file-check-outline" size="20" />
            <div>
              <div class="float-value">{{ state?.reports?.length ?? 0 }} 份</div>
              <div class="float-label">已生成报告</div>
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
              <span>最近生成</span>
              <div class="d-flex align-center ga-2">
                <span class="rs-count">共 <b>{{ state?.reports?.length ?? 0 }}</b> 份</span>
                <v-btn size="small" variant="text" color="primary" prepend-icon="mdi-plus" to="/generate">新建报告</v-btn>
              </div>
            </v-card-title>
            <v-card-text>
              <div v-if="!state?.reports?.length" class="rs-empty">
                <div class="rs-empty-icon">
                  <v-icon icon="mdi-file-document-outline" size="30" />
                </div>
                <div class="rs-empty-title">还没有生成过报告</div>
                <div class="rs-empty-text">选择一份模板并提交渲染任务，生成完成的文件会出现在这里。</div>
                <v-btn class="mt-4" color="primary" prepend-icon="mdi-play-circle-outline" to="/generate">去生成第一份</v-btn>
              </div>
              <v-table v-else density="compact">
                <thead>
                  <tr>
                    <th>文件</th>
                    <th style="width: 170px">生成时间</th>
                    <th style="width: 90px">格式</th>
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
            <v-card-title>快捷入口</v-card-title>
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
            <v-card-title>工作流</v-card-title>
            <v-card-text>
              <div v-for="(step, index) in steps" :key="step.title" class="rs-step">
                <div class="step-index">{{ index + 1 }}</div>
                <div>
                  <div class="text-body-2 font-weight-medium">{{ step.title }}</div>
                  <div class="text-caption rs-muted">{{ step.sub }}</div>
                </div>
              </div>
              <v-alert type="info" variant="tonal" density="compact" class="mt-3">
                模板标签使用 <span class="font-mono">{{ metricTagExample }}</span>，表格使用
                <span class="font-mono">{{ tableTagExample }}</span>。
                <router-link to="/help" class="help-inline-link">查看完整使用帮助 →</router-link>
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

const loading = ref(true)
const state = ref<any>(null)
const metricTagExample = '{{m:ID}}'
const tableTagExample = '{{#t:ID}}'

const quickLinks = [
  { title: '数据源', sub: 'Excel / MySQL / SQLite', to: '/datasources', icon: 'mdi-database-outline' },
  { title: '度量值', sub: '配置统计与派生指标', to: '/metrics', icon: 'mdi-chart-box-outline' },
  { title: '表格', sub: '复用筛选与分组结果', to: '/tables', icon: 'mdi-table-large' },
  { title: '模板', sub: '上传并扫描 Word 模板', to: '/templates', icon: 'mdi-file-word-outline' },
]

const steps = [
  { title: '准备数据', sub: '上传 Excel，或连接 MySQL / SQLite。' },
  { title: '定义度量', sub: '配置聚合、过滤、派生与 SQL 指标。' },
  { title: '绑定模板', sub: '在 Word 中插入标签与图表占位。' },
  { title: '生成下载', sub: '选择输出格式，任务完成后下载。' },
]

const stats = computed(() => [
  {
    label: '数据源',
    value: state.value?.datasources?.length ?? 0,
    hint: projectHint('datasources'),
    icon: 'mdi-database-outline',
    color: '#009688',
    bg: 'rgba(0, 150, 136, 0.11)',
  },
  {
    label: '度量值',
    value: state.value?.metrics?.length ?? 0,
    hint: metricHint.value,
    icon: 'mdi-chart-box-outline',
    color: '#409eff',
    bg: 'rgba(64, 158, 255, 0.11)',
  },
  {
    label: '表格',
    value: state.value?.tables?.length ?? 0,
    hint: '可被模板复用的结果集',
    icon: 'mdi-table-large',
    color: '#7c4dff',
    bg: 'rgba(124, 77, 255, 0.11)',
  },
  {
    label: '报告模板',
    value: state.value?.templates?.length ?? 0,
    hint: '支持 DOCX / HTML / PPTX',
    icon: 'mdi-file-word-outline',
    color: '#e6a23c',
    bg: 'rgba(230, 162, 60, 0.13)',
  },
])

const metricHint = computed(() => {
  const metrics = state.value?.metrics || []
  const derived = metrics.filter((m: any) => m.expression).length
  const sql = metrics.filter((m: any) => m.sql).length
  if (!metrics.length) return '① 尚未配置'
  return `${derived} 个派生 · ${sql} 个 SQL`
})

function projectHint(key: string) {
  const items = state.value?.[key] || []
  const projects = new Set(items.map((item: any) => item.project || '默认项目'))
  return projects.size ? `${projects.size} 个项目` : '尚未配置'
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
