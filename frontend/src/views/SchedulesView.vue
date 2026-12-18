<template>
  <div class="rs-page">
    <div class="rs-page-header">
      <div>
        <h1 class="rs-page-title">{{ $t('定时任务') }}</h1>
        <p class="rs-page-subtitle">{{ $t('按天 / 周 / 月自动生成报告，并通过邮件或企业微信推送。') }}</p>
      </div>
      <div class="rs-page-actions">
        <v-btn variant="outlined" prepend-icon="mdi-refresh" :loading="loading" @click="load">{{ $t('刷新') }}</v-btn>
        <v-btn color="primary" prepend-icon="mdi-plus" @click="openNew">{{ $t('新建任务') }}</v-btn>
      </div>
    </div>

    <v-alert v-if="status && !status.smtpConfigured" type="warning" variant="tonal" density="compact" class="mb-3"> {{ $t('未配置邮件服务器：任务仍会生成报告，但不会发送邮件。请在') }} <code>appsettings.json</code> {{ $t('的') }} <code>Notify:Smtp</code> {{ $t('里填写 Host / Port / User / Password / From。') }} </v-alert>
    <v-alert v-if="status && !status.workerEnabled" type="info" variant="tonal" density="compact" class="mb-3"> {{ $t('定时调度器已关闭（') }}<code>Schedules:WorkerEnabled=false</code>{{ $t('），任务不会自动触发，只能手动「立即运行」。') }} </v-alert>

    <div class="rs-search-card">
      <div class="rs-search-row">
        <v-select
          v-model="projectFilter"
          :items="projectOptions" :item-title="projectFilterTitle"
          :label="$t('按项目筛选')"
          density="compact"
          variant="outlined"
          hide-details
          prepend-inner-icon="mdi-folder-outline"
          class="rs-filter-select"
          @update:model-value="onProjectChange"
        />
        <v-spacer />
        <span class="rs-count">{{ $t('共') }} <b>{{ filtered.length }}</b> {{ $t('个任务') }}</span>
      </div>
    </div>

    <v-alert v-if="error" type="error" variant="tonal" class="mb-3">{{ error }}</v-alert>
    <v-alert v-if="notice" type="success" variant="tonal" density="compact" class="mb-3">{{ notice }}</v-alert>

    <v-table v-if="!loading && filtered.length" density="compact">
      <thead>
        <tr>
          <th>{{ $t('名称') }}</th><th>{{ $t('项目') }}</th><th>{{ $t('模板') }}</th><th>{{ $t('频率') }}</th><th>{{ $t('下次执行') }}</th><th>{{ $t('推送') }}</th><th>{{ $t('状态') }}</th><th />
        </tr>
      </thead>
      <tbody>
        <tr v-for="item in filtered" :key="item.id">
          <td>
            <b>{{ item.name }}</b>
            <div v-if="item.fileName" class="text-caption rs-muted">{{ $t('文件名：') }}{{ item.fileName }}</div>
          </td>
          <td>{{ item.project }}</td>
          <td>{{ item.templateName || item.templateId }}</td>
          <td>{{ frequencyText(item) }}</td>
          <td>{{ item.nextRunAt ? formatTime(item.nextRunAt) : $t('暂无') }}</td>
          <td>
            <div class="d-flex ga-1 flex-wrap">
              <v-chip v-if="(item.emails || []).length" size="x-small" variant="tonal" color="primary"> {{ $t('邮件') }} {{ item.emails.length }}
              </v-chip>
              <v-chip v-if="(item.weComWebhooks || []).length" size="x-small" variant="tonal" color="teal"> {{ $t('企微') }} {{ item.weComWebhooks.length }}
              </v-chip>
              <span v-if="!(item.emails || []).length && !(item.weComWebhooks || []).length" class="text-caption rs-muted">{{ $t('仅生成') }}</span>
            </div>
          </td>
          <td>
            <div class="d-flex align-center ga-2">
              <v-switch
                :model-value="item.enabled"
                density="compact"
                hide-details
                color="primary"
                :loading="busy === item.id"
                @update:model-value="(value) => toggle(item, !!value)"
              />
              <span class="text-caption rs-muted">
                {{ item.lastStatus ? statusText(item) : $t('尚未运行') }}
              </span>
            </div>
          </td>
          <td class="text-right">
            <v-btn size="x-small" variant="text" prepend-icon="mdi-play" :disabled="busy === item.id" @click="runNow(item)">{{ $t('立即运行') }}</v-btn>
            <v-btn size="x-small" variant="text" @click="openEdit(item)">{{ $t('编辑') }}</v-btn>
            <v-btn size="x-small" variant="text" color="error" @click="remove(item)">{{ $t('删除') }}</v-btn>
          </td>
        </tr>
      </tbody>
    </v-table>
    <div v-else-if="!loading && !error" class="rs-empty">
      <div class="rs-empty-title">{{ $t('还没有定时任务') }}</div>
      <div class="rs-empty-text">{{ $t('新建任务后，系统会按设定时间自动生成报告并推送给收件人。') }}</div>
    </div>

    <v-dialog v-model="dialogOpen" max-width="720">
      <v-card>
        <v-card-title>{{ form.id ? $t('编辑定时任务') : $t('新建定时任务') }}</v-card-title>
        <v-card-text>
          <div class="d-flex ga-2 flex-wrap mb-2">
            <v-text-field v-model="form.name" :label="$t('任务名称')" style="max-width: 260px" />
            <v-select v-model="form.project" :items="projectNames" :label="$t('所属项目')" style="max-width: 200px" />
            <v-switch v-model="form.enabled" :label="$t('启用')" color="primary" density="compact" hide-details />
          </div>

          <div class="d-flex ga-2 flex-wrap mb-2">
            <v-select v-model="form.templateId" :items="templateOptions" item-title="name" item-value="id" :label="$t('模板')" style="max-width: 280px" />
            <v-text-field v-model="form.fileName" :label="$t('输出文件名前缀（可选）')" style="max-width: 220px" />
          </div>

          <div class="d-flex ga-2 flex-wrap align-center mb-2">
            <v-select v-model="form.frequency" :items="frequencyOptions" item-title="title" item-value="value" :label="$t('频率')" style="max-width: 140px" />
            <v-text-field v-model="form.time" :label="$t('执行时间')" placeholder="08:30" style="max-width: 120px" />
            <v-select
              v-if="form.frequency === 'weekly'"
              v-model="form.dayOfWeek"
              :items="weekdayOptions"
              item-title="title"
              item-value="value"
              :label="$t('星期')"
              style="max-width: 130px"
            />
            <v-text-field
              v-if="form.frequency === 'monthly'"
              v-model.number="form.dayOfMonth"
              type="number"
              min="1"
              max="31"
              :label="$t('每月几号')"
              style="max-width: 120px"
            />
            <v-select v-model="form.periodMode" :items="periodOptions" item-title="title" item-value="value" :label="$t('报告期')" style="max-width: 200px" />
          </div>

          <div class="text-caption rs-muted mb-2">{{ $t('输出格式：') }}</div>
          <div class="d-flex ga-3 flex-wrap mb-3">
            <v-checkbox v-for="format in formatOptions" :key="format" v-model="form.formats" :value="format" :label="format.toUpperCase()" density="compact" hide-details />
          </div>

          <v-textarea
            v-model="form.paramsText"
            :label="$t('参数 JSON（可选）')"
            rows="3"
            class="mb-2"
            :placeholder="$t('{ &quot;org&quot;: &quot;浦东&quot; }')"
            :hint="$t('报告期会自动写入 period 参数，无需在这里重复。')"
            persistent-hint
          />
          <v-textarea
            v-model="form.emailsText"
            :label="$t('邮件收件人（逗号或换行分隔）')"
            rows="2"
            class="mb-2"
            placeholder="a@example.com, b@example.com"
          />
          <v-textarea
            v-model="form.wecomText"
            :label="$t('企业微信群机器人 Webhook（每行一个）')"
            rows="2"
            class="mb-2"
            placeholder="https://qyapi.weixin.qq.com/cgi-bin/webhook/send?key=..."
          />
          <v-alert v-if="formError" type="error" variant="tonal" density="compact">{{ formError }}</v-alert>
        </v-card-text>
        <v-card-actions>
          <v-spacer />
          <v-btn variant="text" @click="dialogOpen = false">{{ $t('取消') }}</v-btn>
          <v-btn color="primary" :loading="saving" @click="save">{{ $t('保存') }}</v-btn>
        </v-card-actions>
      </v-card>
    </v-dialog>
  </div>
</template>

<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import { apiFetch } from '../lib/api'
import { projectFilterTitle, useProjectFilter } from '../lib/projectFilter'
import { formatDateTime } from '../lib/format'
import { t } from '../i18n'

type Schedule = {
  id: string
  name: string
  project: string
  templateId: string
  templateName?: string | null
  formats: string[]
  params?: Record<string, string>
  fileName?: string | null
  frequency: string
  dayOfWeek: number
  dayOfMonth: number
  time: string
  periodMode: string
  emails: string[]
  weComWebhooks: string[]
  enabled: boolean
  lastRunAt?: string | null
  lastStatus?: string | null
  lastMessage?: string | null
  nextRunAt?: string | null
}

const { projectFilter, projectOptions, setProjectNames, onProjectChange } = useProjectFilter()
const schedules = ref<Schedule[]>([])
const templates = ref<any[]>([])
const projectNames = ref<string[]>(['默认项目'])
const status = ref<any>(null)
const loading = ref(true)
const error = ref('')
const notice = ref('')
const busy = ref('')

const dialogOpen = ref(false)
const saving = ref(false)
const formError = ref('')
const form = ref({
  id: '',
  name: '',
  project: '默认项目',
  templateId: '',
  fileName: '',
  formats: ['docx'] as string[],
  frequency: 'weekly',
  dayOfWeek: 1,
  dayOfMonth: 1,
  time: '08:30',
  periodMode: 'previous-week',
  paramsText: '{}',
  emailsText: '',
  wecomText: '',
  enabled: true,
})

const frequencyOptions = computed(() => [
  { title: t('每天'), value: 'daily' },
  { title: t('每周'), value: 'weekly' },
  { title: t('每月'), value: 'monthly' },
])
const weekdayOptions = computed(() => [
  { title: t('周一'), value: 1 }, { title: t('周二'), value: 2 }, { title: t('周三'), value: 3 },
  { title: t('周四'), value: 4 }, { title: t('周五'), value: 5 }, { title: t('周六'), value: 6 }, { title: t('周日'), value: 7 },
])
const periodOptions = computed(() => [
  { title: t('不指定（用参数里的 period）'), value: 'none' },
  { title: t('当天'), value: 'current-day' },
  { title: t('前一天'), value: 'previous-day' },
  { title: t('本周'), value: 'current-week' },
  { title: t('上一周'), value: 'previous-week' },
  { title: t('本月'), value: 'current-month' },
  { title: t('上个月'), value: 'previous-month' },
])
const formatOptions = ['docx', 'pdf', 'html', 'pptx']

const filtered = computed(() =>
  projectFilter.value === '全部项目'
    ? schedules.value
    : schedules.value.filter((item) => (item.project || '默认项目') === projectFilter.value),
)
const templateOptions = computed(() =>
  templates.value.filter((item) => !form.value.project || (item.project || '默认项目') === form.value.project),
)

function frequencyText(item: Schedule) {
  if (item.frequency === 'daily') return t('每天 {time}', { time: item.time })
  if (item.frequency === 'weekly') {
    const day = weekdayOptions.value.find((day) => day.value === item.dayOfWeek)?.title || ''
    return t('每周{day} {time}', { day, time: item.time })
  }
  return t('每月 {day} 号 {time}', { day: item.dayOfMonth, time: item.time })
}

function statusText(item: Schedule) {
  const label = item.lastStatus === 'queued' ? t('已触发') : item.lastStatus === 'failed' ? t('触发失败') : item.lastStatus
  const at = item.lastRunAt ? formatDateTime(item.lastRunAt) : ''
  return at ? `${label} · ${at}` : String(label || '')
}

function formatTime(value: string) {
  return formatDateTime(value)
}

async function load() {
  loading.value = true
  error.value = ''
  try {
    const state = await apiFetch<any>('/api/state')
    templates.value = state.templates || []
    try {
      projectNames.value = (await apiFetch<any[]>('/api/projects')).map((project) => project.name)
    } catch {
      projectNames.value = ['默认项目']
    }
    schedules.value = await apiFetch<Schedule[]>('/api/schedules')
    setProjectNames(schedules.value.map((item) => item.project || '默认项目'))
    try { status.value = await apiFetch<any>('/api/schedules/status') } catch { status.value = null }
  } catch (e: any) {
    error.value = e?.message || t('加载失败')
  } finally {
    loading.value = false
  }
}

function resetForm() {
  form.value = {
    id: '',
    name: '',
    project: projectFilter.value !== '全部项目' ? projectFilter.value : '默认项目',
    templateId: '',
    fileName: '',
    formats: ['docx'],
    frequency: 'weekly',
    dayOfWeek: 1,
    dayOfMonth: 1,
    time: '08:30',
    periodMode: 'previous-week',
    paramsText: '{}',
    emailsText: '',
    wecomText: '',
    enabled: true,
  }
  formError.value = ''
}

function openNew() {
  resetForm()
  dialogOpen.value = true
}

function openEdit(item: Schedule) {
  form.value = {
    id: item.id,
    name: item.name,
    project: item.project || '默认项目',
    templateId: item.templateId,
    fileName: item.fileName || '',
    formats: item.formats?.length ? [...item.formats] : ['docx'],
    frequency: item.frequency || 'weekly',
    dayOfWeek: item.dayOfWeek || 1,
    dayOfMonth: item.dayOfMonth || 1,
    time: item.time || '08:30',
    periodMode: item.periodMode || 'none',
    paramsText: JSON.stringify(item.params || {}, null, 2),
    emailsText: (item.emails || []).join('\n'),
    wecomText: (item.weComWebhooks || []).join('\n'),
    enabled: item.enabled !== false,
  }
  formError.value = ''
  dialogOpen.value = true
}

function splitList(text: string) {
  return text.split(/[,，;\n]/).map((item) => item.trim()).filter(Boolean)
}

async function save() {
  formError.value = ''
  if (!form.value.name.trim()) return (formError.value = t('请填写任务名称'))
  if (!form.value.templateId) return (formError.value = t('请选择模板'))
  if (!form.value.formats.length) return (formError.value = t('至少选择一种输出格式'))

  let params: Record<string, string> = {}
  if (form.value.paramsText.trim()) {
    try {
      const parsed = JSON.parse(form.value.paramsText)
      if (parsed && typeof parsed === 'object' && !Array.isArray(parsed)) {
        params = Object.fromEntries(Object.entries(parsed).map(([key, value]) => [key, String(value ?? '')]))
      } else {
        return (formError.value = t('参数必须是 JSON 对象'))
      }
    } catch {
      return (formError.value = t('参数 JSON 格式不正确'))
    }
  }

  saving.value = true
  try {
    await apiFetch('/api/schedules', {
      method: 'POST',
      body: JSON.stringify({
        id: form.value.id || '',
        name: form.value.name.trim(),
        project: form.value.project,
        templateId: form.value.templateId,
        fileName: form.value.fileName.trim() || null,
        formats: form.value.formats,
        frequency: form.value.frequency,
        dayOfWeek: form.value.dayOfWeek,
        dayOfMonth: form.value.dayOfMonth,
        time: form.value.time,
        periodMode: form.value.periodMode,
        params,
        emails: splitList(form.value.emailsText),
        weComWebhooks: splitList(form.value.wecomText),
        enabled: form.value.enabled,
      }),
    })
    dialogOpen.value = false
    await load()
  } catch (e: any) {
    formError.value = e?.message || t('保存失败')
  } finally {
    saving.value = false
  }
}

async function toggle(item: Schedule, value: boolean) {
  busy.value = item.id
  try {
    await apiFetch(`/api/schedules/${encodeURIComponent(item.id)}/toggle`, {
      method: 'POST',
      body: JSON.stringify({ enabled: value }),
    })
    item.enabled = value
  } catch (e: any) {
    alert(e?.message || t('操作失败'))
  } finally {
    busy.value = ''
  }
}

async function runNow(item: Schedule) {
  busy.value = item.id
  notice.value = ''
  try {
    const res = await apiFetch<{ jobId: string }>(`/api/schedules/${encodeURIComponent(item.id)}/run`, { method: 'POST' })
    notice.value = t('已提交生成任务：{id}，完成后会推送给收件人。', { id: res.jobId })
    await load()
  } catch (e: any) {
    alert(e?.message || t('触发失败'))
  } finally {
    busy.value = ''
  }
}

async function remove(item: Schedule) {
  if (!confirm(t('删除定时任务「{name}」？已生成的报告不受影响。', { name: item.name }))) return
  try {
    await apiFetch(`/api/schedules/${encodeURIComponent(item.id)}`, { method: 'DELETE' })
    await load()
  } catch (e: any) {
    alert(e?.message || t('删除失败'))
  }
}

onMounted(load)
</script>
