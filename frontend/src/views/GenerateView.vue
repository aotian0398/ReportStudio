<template>
  <div class="rs-page">
    <div class="rs-page-header">
      <div>
        <h1 class="rs-page-title">生成报告</h1>
        <p class="rs-page-subtitle">选择模板、填写参数并提交渲染任务，支持 DOCX / PDF / HTML / PPTX。</p>
      </div>
      <div class="rs-page-actions">
        <v-btn variant="outlined" prepend-icon="mdi-file-word-outline" to="/templates">管理模板</v-btn>
      </div>
    </div>

    <v-progress-linear v-if="loading" indeterminate color="primary" rounded />

    <v-row v-else align="start">
      <v-col cols="12" lg="8">
        <v-card>
          <v-card-title>报告配置</v-card-title>
          <v-card-text>
            <div class="rs-section-title">1. 选择模板</div>
            <div class="d-flex ga-2 align-center flex-wrap mb-5">
              <v-select
                v-model="templateId"
                :items="templates"
                item-title="name"
                item-value="id"
                label="模板"
                class="flex-grow-1"
                style="min-width: 220px"
                prepend-inner-icon="mdi-file-word-outline"
              />
              <v-btn
                variant="outlined"
                prepend-icon="mdi-file-search-outline"
                :loading="previewing"
                :disabled="!templateId"
                @click="previewTemplate"
              >
                预览模板
              </v-btn>
            </div>

            <div class="rs-section-title">2. 输出格式</div>
            <div class="format-grid mb-5">
              <div
                v-for="option in formatOptions"
                :key="option.value"
                class="format-option"
                :class="{ 'is-active': formats.includes(option.value) }"
                @click="toggleFormat(option.value)"
              >
                <div class="format-icon">
                  <v-icon :icon="option.icon" size="19" />
                </div>
                <div>
                  <div class="format-name">{{ option.name }}</div>
                  <div class="format-sub">{{ option.sub }}</div>
                </div>
                <v-icon
                  v-if="formats.includes(option.value)"
                  class="format-check"
                  icon="mdi-check-circle"
                  size="16"
                />
              </div>
            </div>

            <div class="rs-section-title">3. 报告期与对比</div>
            <div class="d-flex ga-2 flex-wrap mb-2">
              <v-select
                v-model="periodType"
                :items="periodTypes"
                label="报告期类型"
                density="compact"
                variant="outlined"
                hide-details
                style="max-width: 150px"
              />
              <v-text-field
                v-if="periodType !== 'none'"
                v-model="periodStart"
                type="date"
                label="开始日期"
                density="compact"
                variant="outlined"
                hide-details
                style="max-width: 170px"
              />
              <v-text-field
                v-if="periodType === 'custom'"
                v-model="periodEnd"
                type="date"
                label="结束日期"
                density="compact"
                variant="outlined"
                hide-details
                style="max-width: 170px"
              />
              <v-chip v-if="periodKeyPreview" color="primary" variant="tonal" class="align-self-center">
                {{ periodKeyPreview }}
              </v-chip>
            </div>
            <div class="d-flex ga-2 flex-wrap align-center mb-4">
              <v-select
                v-model="comparePrevId"
                :items="snapshotOptions"
                label="环比对比快照"
                density="compact"
                variant="outlined"
                hide-details
                :disabled="!templateId"
                style="max-width: 240px"
              />
              <v-select
                v-model="compareYoyId"
                :items="snapshotOptions"
                label="同比对比快照"
                density="compact"
                variant="outlined"
                hide-details
                :disabled="!templateId"
                style="max-width: 240px"
              />
              <v-checkbox
                v-model="syncPeriodParam"
                label="写入 period 参数"
                density="compact"
                hide-details
                :disabled="periodType === 'none'"
              />
            </div>
            <div class="text-caption rs-muted mb-5">
              留空「报告期」时，会从参数 JSON 的 <code>period</code> 推断本期区间；对比快照留空时按报告期自动匹配。
            </div>

            <div class="rs-section-title">4. 文件与参数</div>
            <v-text-field
              v-model="fileName"
              label="文件名（可选）"
              class="mb-3"
              placeholder="例如 设备巡检报告"
              prepend-inner-icon="mdi-file-outline"
            />
            <v-textarea
              v-model="paramsText"
              label="参数 JSON（可选）"
              rows="5"
              class="mb-4"
              placeholder='{"reportNo":"EPRI-2026-001"}'
              prepend-inner-icon="mdi-braces"
              hint="键名需要与模板中的参数标签一致。"
              persistent-hint
            />

            <div class="d-flex ga-2 flex-wrap">
              <v-btn color="primary" prepend-icon="mdi-play" :loading="submitting" :disabled="!templateId" @click="submit">
                提交渲染任务
              </v-btn>
              <v-btn variant="text" prepend-icon="mdi-restore" @click="paramsText = '{}'">重置参数</v-btn>
            </div>

            <v-alert v-if="msg" type="success" variant="tonal" class="mt-4">{{ msg }}</v-alert>
            <v-alert v-if="err" type="error" variant="tonal" class="mt-4">{{ err }}</v-alert>
          </v-card-text>
        </v-card>

        <v-card v-if="previewData" class="mt-4">
          <v-card-title class="rs-table-toolbar">
            <span>模板扫描结果</span>
            <v-btn size="small" variant="text" prepend-icon="mdi-close" @click="previewData = null">关闭</v-btn>
          </v-card-title>
          <v-card-text>
            <pre class="code-block">{{ JSON.stringify(previewData, null, 2) }}</pre>
          </v-card-text>
        </v-card>
      </v-col>

      <v-col cols="12" lg="4">
        <v-card>
          <v-card-title>生成摘要</v-card-title>
          <v-card-text>
            <div class="rs-summary-list">
              <div class="rs-summary-row">
                <span class="label">模板</span>
                <span class="value">{{ selectedTemplateName || '未选择' }}</span>
              </div>
              <div class="rs-summary-row">
                <span class="label">输出格式</span>
                <span class="value">{{ selectedFormatNames || '未选择' }}</span>
              </div>
              <div class="rs-summary-row">
                <span class="label">文件名</span>
                <span class="value">{{ fileName || '自动生成' }}</span>
              </div>
            </div>
          </v-card-text>
        </v-card>

        <v-card v-if="jobInfo" class="mt-4">
          <v-card-title class="rs-table-toolbar">
            <span>任务状态</span>
            <v-chip size="small" variant="tonal" :color="jobChipColor">{{ jobStatusLabel }}</v-chip>
          </v-card-title>
          <v-card-text>
            <div class="job-status-head">
              <div class="job-status-icon" :style="{ background: jobIconBg, color: jobIconColor }">
                <v-icon :icon="jobIcon" size="22" />
              </div>
              <div>
                <div class="job-status-title">{{ jobStatusLabel }}</div>
                <div class="job-status-sub">任务 ID：{{ jobInfo.id }}</div>
              </div>
            </div>

            <v-alert v-if="jobInfo.error" type="error" variant="tonal" density="compact">{{ jobInfo.error }}</v-alert>

            <div v-if="jobInfo.files" class="d-flex flex-column ga-2">
              <v-btn
                v-if="jobInfo.files.docx"
                variant="outlined"
                prepend-icon="mdi-file-word-outline"
                :href="jobInfo.files.docx"
                target="_blank"
              >
                下载 DOCX
              </v-btn>
              <v-btn
                v-if="jobInfo.files.pdf"
                variant="outlined"
                prepend-icon="mdi-file-pdf-box"
                :href="jobInfo.files.pdf"
                target="_blank"
              >
                下载 PDF
              </v-btn>
              <v-btn
                v-if="jobInfo.files.html"
                variant="outlined"
                prepend-icon="mdi-language-html5"
                :href="jobInfo.files.html"
                target="_blank"
              >
                下载 HTML
              </v-btn>
              <v-btn
                v-if="jobInfo.files.pptx"
                variant="outlined"
                prepend-icon="mdi-file-powerpoint-outline"
                :href="jobInfo.files.pptx"
                target="_blank"
              >
                下载 PPTX
              </v-btn>
            </div>

            <div v-if="jobInfo.status === 'queued' || jobInfo.status === 'running'" class="text-body-2 rs-muted mt-3">
              <v-progress-linear indeterminate color="primary" rounded class="mb-3" />
              正在渲染，页面会自动刷新状态…
            </div>

            <div v-if="jobInfo.period || jobInfo.comparedPrev || jobInfo.comparedYoy" class="text-caption rs-muted mt-3">
              <div v-if="jobInfo.period?.key">报告期：{{ jobInfo.period.key }}</div>
              <div>
                环比：{{ jobInfo.comparedPrev?.periodKey || '无' }} · 同比：{{ jobInfo.comparedYoy?.periodKey || '无' }}
              </div>
              <div v-if="jobInfo.snapshotId">已保存快照</div>
            </div>
          </v-card-text>
        </v-card>

        <v-card class="mt-4">
          <v-card-title>生成流程</v-card-title>
          <v-card-text>
            <div v-for="(step, index) in workflow" :key="step.title" class="rs-step">
              <div class="step-index">{{ index + 1 }}</div>
              <div>
                <div class="text-body-2 font-weight-medium">{{ step.title }}</div>
                <div class="text-caption rs-muted">{{ step.sub }}</div>
              </div>
            </div>
          </v-card-text>
        </v-card>

        <v-card class="mt-4">
          <v-card-title>小提示</v-card-title>
          <v-card-text class="text-body-2 rs-muted">
            生成任务通常会在几秒内完成。DOCX 可直接编辑，PDF 适合分享，PPTX 适合做汇报演示。
          </v-card-text>
        </v-card>
      </v-col>
    </v-row>
  </div>
</template>

<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { apiFetch } from '../lib/api'

const loading = ref(true)
const templates = ref<any[]>([])
const templateId = ref('')
const formats = ref<string[]>(['docx'])
const fileName = ref('')
const paramsText = ref('{}')
const submitting = ref(false)
const jobInfo = ref<any>(null)
const msg = ref('')
const err = ref('')
const previewing = ref(false)
const previewData = ref<any>(null)
let pollTimer: any = null

const periodTypes = [
  { title: '不指定', value: 'none' },
  { title: '日', value: 'day' },
  { title: '周', value: 'week' },
  { title: '月', value: 'month' },
  { title: '季', value: 'quarter' },
  { title: '年', value: 'year' },
  { title: '自定义区间', value: 'custom' }
]
const periodType = ref('none')
const periodStart = ref('')
const periodEnd = ref('')
const syncPeriodParam = ref(true)
const snapshots = ref<any[]>([])
const comparePrevId = ref('')
const compareYoyId = ref('')

const snapshotOptions = computed(() => [
  { title: '自动匹配', value: '' },
  ...snapshots.value.map((s) => ({
    title: `${s.periodKey || s.id}（${(s.createdAt || '').slice(0, 10)}）`,
    value: s.id
  }))
])

function pad2(value: number) {
  return String(value).padStart(2, '0')
}

function ymd(date: Date) {
  return `${date.getFullYear()}-${pad2(date.getMonth() + 1)}-${pad2(date.getDate())}`
}

function isoWeekOf(date: Date) {
  const d = new Date(Date.UTC(date.getFullYear(), date.getMonth(), date.getDate()))
  const day = d.getUTCDay() || 7
  d.setUTCDate(d.getUTCDate() + 4 - day)
  const yearStart = new Date(Date.UTC(d.getUTCFullYear(), 0, 1))
  const week = Math.ceil(((d.getTime() - yearStart.getTime()) / 86400000 + 1) / 7)
  return { year: d.getUTCFullYear(), week }
}

function endOf(start: Date, type: string) {
  const d = new Date(start)
  switch (type) {
    case 'week': d.setDate(d.getDate() + 6); break
    case 'month': d.setMonth(d.getMonth() + 1, 0); break
    case 'quarter': d.setMonth(Math.floor(d.getMonth() / 3) * 3 + 3, 0); break
    case 'year': d.setMonth(11, 31); break
  }
  return d
}

const periodKeyPreview = computed(() => {
  if (periodType.value === 'none' || !periodStart.value) return ''
  const start = new Date(periodStart.value + 'T00:00:00')
  if (Number.isNaN(start.getTime())) return ''
  const end = periodType.value === 'custom'
    ? (periodEnd.value ? new Date(periodEnd.value + 'T00:00:00') : new Date(start))
    : endOf(start, periodType.value)
  switch (periodType.value) {
    case 'day': return ymd(start)
    case 'week': { const { year, week } = isoWeekOf(start); return `${year}-W${pad2(week)}` }
    case 'month': return `${start.getFullYear()}-${pad2(start.getMonth() + 1)}`
    case 'quarter': return `${start.getFullYear()}-Q${Math.floor(start.getMonth() / 3) + 1}`
    case 'year': return `${start.getFullYear()}`
    default: return `${ymd(start)}~${ymd(end)}`
  }
})

// 选择报告期后同步到参数 JSON，避免用户两处各写一份导致不一致。
// 只清理自己写入的值：用户手写的 period 不会被误删。
let lastAutoPeriod = ''
watch([periodKeyPreview, syncPeriodParam], ([key, sync]) => {
  let current: any
  try {
    current = paramsText.value.trim() ? JSON.parse(paramsText.value) : {}
  } catch {
    return
  }
  if (!current || typeof current !== 'object' || Array.isArray(current)) return

  if (!sync) {
    lastAutoPeriod = ''
    return
  }
  if (!key) {
    if (lastAutoPeriod && current.period === lastAutoPeriod) {
      delete current.period
      paramsText.value = JSON.stringify(current, null, 2)
    }
    lastAutoPeriod = ''
    return
  }
  if (current.period === key) {
    lastAutoPeriod = key
    return
  }
  current.period = key
  lastAutoPeriod = key
  paramsText.value = JSON.stringify(current, null, 2)
})

const formatOptions = [
  { value: 'docx', name: 'Word', sub: '可编辑 DOCX', icon: 'mdi-file-word-outline' },
  { value: 'pdf', name: 'PDF', sub: '便于分享归档', icon: 'mdi-file-pdf-box' },
  { value: 'pptx', name: 'PPTX', sub: '演示幻灯片', icon: 'mdi-file-powerpoint-outline' },
  { value: 'html', name: 'HTML', sub: '网页预览', icon: 'mdi-language-html5' },
]

const workflow = [
  { title: '选择模板', sub: '从已上传的 Word / HTML / PPTX 模板中选择。' },
  { title: '填写参数', sub: '使用 JSON 传入报告编号、日期等动态内容。' },
  { title: '提交并下载', sub: '任务完成后即可下载生成的文件。' },
]

const selectedTemplateName = computed(() => {
  const found = templates.value.find((t) => t.id === templateId.value)
  return found?.name || ''
})

const selectedFormatNames = computed(() =>
  formatOptions
    .filter((option) => formats.value.includes(option.value))
    .map((option) => option.name)
    .join(' / '),
)

const jobStatusLabel = computed(() => {
  const status = jobInfo.value?.status
  if (status === 'succeeded') return '生成完成'
  if (status === 'failed') return '生成失败'
  if (status === 'running') return '正在渲染'
  return '等待处理'
})

const jobChipColor = computed(() => {
  const status = jobInfo.value?.status
  if (status === 'succeeded') return 'success'
  if (status === 'failed') return 'error'
  return 'info'
})

const jobIcon = computed(() => {
  const status = jobInfo.value?.status
  if (status === 'succeeded') return 'mdi-check-circle-outline'
  if (status === 'failed') return 'mdi-alert-circle-outline'
  return 'mdi-clock-outline'
})

const jobIconColor = computed(() => {
  const status = jobInfo.value?.status
  if (status === 'succeeded') return '#67c23a'
  if (status === 'failed') return '#f56c6c'
  return '#009688'
})

const jobIconBg = computed(() => {
  const status = jobInfo.value?.status
  if (status === 'succeeded') return 'rgba(103, 194, 58, 0.12)'
  if (status === 'failed') return 'rgba(245, 108, 108, 0.12)'
  return 'rgba(0, 150, 136, 0.1)'
})

function toggleFormat(value: string) {
  if (formats.value.includes(value)) {
    formats.value = formats.value.filter((item) => item !== value)
  } else {
    formats.value = [...formats.value, value]
  }
}

async function load() {
  loading.value = true
  try {
    const s = await apiFetch<any>('/api/state')
    templates.value = s.templates || []
    if (!templateId.value && templates.value.length) {
      templateId.value = templates.value[0].id
      await loadSnapshots()
    }
  } catch (e: any) {
    err.value = e?.message || '加载失败'
  } finally {
    loading.value = false
  }
}

async function loadSnapshots() {
  if (!templateId.value) {
    snapshots.value = []
    return
  }
  try {
    snapshots.value = await apiFetch<any[]>(
      `/api/snapshots?templateId=${encodeURIComponent(templateId.value)}&limit=100`,
    )
  } catch {
    snapshots.value = []
  }
}

async function previewTemplate() {
  if (!templateId.value) return
  previewing.value = true
  previewData.value = null
  err.value = ''
  try {
    const res = await apiFetch<any>(`/api/templates/${encodeURIComponent(templateId.value)}/scan`, { method: 'POST' })
    previewData.value = res
  } catch (e: any) {
    err.value = e?.message || '预览失败'
  } finally {
    previewing.value = false
  }
}

async function submit() {
  msg.value = ''
  err.value = ''
  jobInfo.value = null
  if (pollTimer) {
    clearInterval(pollTimer)
    pollTimer = null
  }
  let params: any = {}
  try {
    params = paramsText.value.trim() ? JSON.parse(paramsText.value) : {}
  } catch {
    err.value = '参数 JSON 格式不正确'
    return
  }
  if (!formats.value.length) {
    err.value = '请至少选择一种输出格式'
    return
  }
  submitting.value = true
  try {
    const body: any = { templateId: templateId.value, params, formats: formats.value }
    if (fileName.value.trim()) body.fileName = fileName.value.trim()

    if (periodType.value !== 'none' && periodStart.value) {
      const start = new Date(periodStart.value + 'T00:00:00')
      if (Number.isNaN(start.getTime())) {
        err.value = '报告期开始日期无效'
        return
      }
      const end = periodType.value === 'custom'
        ? (periodEnd.value ? new Date(periodEnd.value + 'T00:00:00') : new Date(start))
        : endOf(start, periodType.value)
      const key = periodKeyPreview.value
      body.period = { key, start: ymd(start), end: ymd(end), granularity: periodType.value }
      if (syncPeriodParam.value && key) params.period = key
    }
    if (comparePrevId.value) body.comparePrevId = comparePrevId.value
    if (compareYoyId.value) body.compareYoyId = compareYoyId.value

    const res = await apiFetch<any>('/api/jobs', { method: 'POST', body: JSON.stringify(body) })
    jobInfo.value = res
    pollTimer = setInterval(pollJob, 2000)
  } catch (e: any) {
    err.value = e?.message || '提交失败'
  } finally {
    submitting.value = false
  }
}

async function pollJob() {
  if (!jobInfo.value?.id) return
  try {
    const res = await apiFetch<any>(`/api/jobs/${jobInfo.value.id}`)
    jobInfo.value = res
    if (res.status === 'succeeded' || res.status === 'failed') {
      if (pollTimer) {
        clearInterval(pollTimer)
        pollTimer = null
      }
      if (res.status === 'succeeded') msg.value = '生成完成'
      else err.value = res.error || '生成失败'
    }
  } catch {
    /* keep polling */
  }
}

onMounted(load)

watch(templateId, async () => {
  comparePrevId.value = ''
  compareYoyId.value = ''
  await loadSnapshots()
})

onBeforeUnmount(() => {
  if (pollTimer) clearInterval(pollTimer)
})
</script>
