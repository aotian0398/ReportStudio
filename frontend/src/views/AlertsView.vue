<template>
  <div class="rs-page">
    <div class="rs-page-header">
      <div>
        <h1 class="rs-page-title">告警</h1>
        <p class="rs-page-subtitle">按天 / 周 / 月检查指标是否越过阈值，异常时通过邮件或企业微信通知。</p>
      </div>
      <div class="rs-page-actions">
        <v-btn variant="outlined" prepend-icon="mdi-refresh" :loading="loading" @click="load">刷新</v-btn>
        <v-btn color="primary" prepend-icon="mdi-plus" @click="openNew">新建告警</v-btn>
      </div>
    </div>

    <v-alert v-if="status && !status.smtpConfigured" type="warning" variant="tonal" density="compact" class="mb-3">
      未配置邮件服务器：告警仍会评估并记录状态，但不会发邮件。可在 <code>appsettings.json</code> 的
      <code>Notify:Smtp</code> 中配置。
    </v-alert>
    <v-alert v-if="status && !status.workerEnabled" type="info" variant="tonal" density="compact" class="mb-3">
      告警调度器已关闭（<code>Alerts:WorkerEnabled=false</code>），只能手动「立即检测」。
    </v-alert>

    <div class="rs-search-card">
      <div class="rs-search-row">
        <v-select
          v-model="projectFilter"
          :items="projectOptions"
          label="按项目筛选"
          density="compact"
          variant="outlined"
          hide-details
          prepend-inner-icon="mdi-folder-outline"
          class="rs-filter-select"
          @update:model-value="onProjectChange"
        />
        <v-spacer />
        <span class="rs-count">共 <b>{{ filtered.length }}</b> 条告警</span>
      </div>
    </div>

    <v-alert v-if="error" type="error" variant="tonal" class="mb-3">{{ error }}</v-alert>
    <v-alert v-if="notice" type="success" variant="tonal" density="compact" class="mb-3">{{ notice }}</v-alert>

    <v-table v-if="!loading && filtered.length" density="compact">
      <thead>
        <tr>
          <th>名称</th><th>项目</th><th>监控指标</th><th>条件</th><th>频率</th>
          <th>上次结果</th><th>启用</th><th />
        </tr>
      </thead>
      <tbody>
        <tr v-for="item in filtered" :key="item.id">
          <td>
            <b>{{ item.name }}</b>
            <div class="text-caption rs-muted">
              {{ (item.emails || []).length ? '邮件 ' + item.emails.length : '' }}
              {{ (item.emails || []).length && (item.weComWebhooks || []).length ? ' · ' : '' }}
              {{ (item.weComWebhooks || []).length ? '企微 ' + item.weComWebhooks.length : '' }}
              {{ !(item.emails || []).length && !(item.weComWebhooks || []).length ? '仅记录状态' : '' }}
            </div>
          </td>
          <td>{{ item.project }}</td>
          <td>{{ item.metricName || item.metricId }}</td>
          <td class="text-no-wrap">{{ item.operator }} {{ formatNumber(item.threshold) }}</td>
          <td>{{ frequencyText(item) }}</td>
          <td>
            <v-chip v-if="item.lastStatus === 'firing'" size="x-small" color="error" variant="tonal">告警</v-chip>
            <v-chip v-else-if="item.lastStatus === 'ok'" size="x-small" color="success" variant="tonal">正常</v-chip>
            <v-chip v-else-if="item.lastStatus === 'failed'" size="x-small" color="warning" variant="tonal">失败</v-chip>
            <span v-else class="text-caption rs-muted">尚未检测</span>
            <div v-if="item.lastValue !== null && item.lastValue !== undefined" class="text-caption rs-muted">
              当前值 {{ formatNumber(item.lastValue) }}
            </div>
          </td>
          <td>
            <v-switch
              :model-value="item.enabled"
              density="compact"
              hide-details
              color="primary"
              :loading="busy === item.id"
              @update:model-value="(value) => toggle(item, !!value)"
            />
          </td>
          <td class="text-right">
            <v-btn size="x-small" variant="text" prepend-icon="mdi-play" :loading="busy === item.id" @click="runNow(item)">
              立即检测
            </v-btn>
            <v-btn size="x-small" variant="text" @click="openEdit(item)">编辑</v-btn>
            <v-btn size="x-small" variant="text" color="error" @click="remove(item)">删除</v-btn>
          </td>
        </tr>
      </tbody>
    </v-table>
    <div v-else-if="!loading && !error" class="rs-empty">
      <div class="rs-empty-title">还没有告警</div>
      <div class="rs-empty-text">新建告警后，系统会按设定时间检查指标，越过阈值时通知收件人。</div>
    </div>

    <v-dialog v-model="dialogOpen" max-width="720">
      <v-card>
        <v-card-title>{{ form.id ? '编辑告警' : '新建告警' }}</v-card-title>
        <v-card-text>
          <div class="d-flex ga-2 flex-wrap mb-2">
            <v-text-field v-model="form.name" label="告警名称" style="max-width: 260px" />
            <v-select v-model="form.project" :items="projectChoices" label="所属项目" style="max-width: 200px" />
            <v-switch v-model="form.enabled" label="启用" color="primary" density="compact" hide-details />
          </div>

          <div class="d-flex ga-2 flex-wrap align-center mb-2">
            <v-select
              v-model="form.metricId"
              :items="metricOptions"
              item-title="title"
              item-value="value"
              label="监控指标（标量）"
              style="min-width: 260px"
            />
            <v-select
              v-model="form.operator"
              :items="operatorOptions"
              label="条件"
              style="max-width: 110px"
            />
            <v-text-field v-model.number="form.threshold" type="number" label="阈值" style="max-width: 140px" />
          </div>
          <div class="text-caption rs-muted mb-3">
            当「指标 {{ form.operator }} {{ formatNumber(form.threshold) }}」成立时告警。
            <span v-if="form.compareMode !== 'none'">
              消息里会带上{{ form.compareMode === 'prev' ? '上期' : '去年同期' }}的数值与变化率（取渲染快照，需要先设置报告期）。
            </span>
          </div>

          <div class="d-flex ga-2 flex-wrap align-center mb-2">
            <v-select
              v-model="form.frequency"
              :items="frequencyOptions"
              item-title="title"
              item-value="value"
              label="频率"
              style="max-width: 140px"
            />
            <v-text-field v-model="form.time" label="执行时间" placeholder="08:30" style="max-width: 120px" />
            <v-select
              v-if="form.frequency === 'weekly'"
              v-model="form.dayOfWeek"
              :items="weekdayOptions"
              item-title="title"
              item-value="value"
              label="星期"
              style="max-width: 130px"
            />
            <v-text-field
              v-if="form.frequency === 'monthly'"
              v-model.number="form.dayOfMonth"
              type="number"
              min="1"
              max="31"
              label="每月几号"
              style="max-width: 120px"
            />
            <v-select
              v-model="form.periodMode"
              :items="periodOptions"
              item-title="title"
              item-value="value"
              label="报告期"
              style="max-width: 200px"
            />
            <v-select
              v-model="form.compareMode"
              :items="compareOptions"
              item-title="title"
              item-value="value"
              label="消息对比"
              style="max-width: 190px"
            />
          </div>

          <v-checkbox
            v-model="form.notifyOnChangeOnly"
            label="仅在状态变化时通知（正常→告警、告警→恢复各一次）"
            density="compact"
            hide-details
            class="mb-2"
          />
          <v-textarea
            v-model="form.paramsText"
            label="参数 JSON（可选）"
            rows="2"
            class="mb-2"
            placeholder='{ "org": "浦东" }'
            hint="报告期会自动写入 period 参数。"
            persistent-hint
          />
          <v-textarea
            v-model="form.emailsText"
            label="邮件收件人（逗号或换行分隔）"
            rows="2"
            class="mb-2"
            placeholder="a@example.com, b@example.com"
          />
          <v-textarea
            v-model="form.wecomText"
            label="企业微信群机器人 Webhook（每行一个）"
            rows="2"
            class="mb-2"
            placeholder="https://qyapi.weixin.qq.com/cgi-bin/webhook/send?key=..."
          />
          <v-alert v-if="formError" type="error" variant="tonal" density="compact">{{ formError }}</v-alert>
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
import { computed, onMounted, ref } from 'vue'
import { apiFetch } from '../lib/api'
import { useProjectFilter } from '../lib/projectFilter'

type Alert = {
  id: string
  name: string
  project: string
  metricId: string
  metricName?: string | null
  operator: string
  threshold: number
  frequency: string
  dayOfWeek: number
  dayOfMonth: number
  time: string
  periodMode: string
  emails: string[]
  weComWebhooks: string[]
  notifyOnChangeOnly: boolean
  enabled: boolean
  lastStatus?: string | null
  lastValue?: number | null
  lastMessage?: string | null
  lastRunAt?: string | null
  nextRunAt?: string | null
}

const { projectFilter, projectOptions, projectChoices, setProjectNames, onProjectChange } = useProjectFilter()
const alerts = ref<Alert[]>([])
const metrics = ref<any[]>([])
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
  metricId: '',
  operator: '>',
  threshold: 0,
  frequency: 'daily',
  dayOfWeek: 1,
  dayOfMonth: 1,
  time: '08:30',
  periodMode: 'none',
  compareMode: 'none',
  paramsText: '{}',
  emailsText: '',
  wecomText: '',
  notifyOnChangeOnly: true,
  enabled: true,
})

const operatorOptions = ['>', '>=', '<', '<=', '=', '!=']
const frequencyOptions = [
  { title: '每天', value: 'daily' },
  { title: '每周', value: 'weekly' },
  { title: '每月', value: 'monthly' },
]
const weekdayOptions = [
  { title: '周一', value: 1 }, { title: '周二', value: 2 }, { title: '周三', value: 3 },
  { title: '周四', value: 4 }, { title: '周五', value: 5 }, { title: '周六', value: 6 }, { title: '周日', value: 7 },
]
const compareOptions = [
  { title: '不对比', value: 'none' },
  { title: '环比（较上期）', value: 'prev' },
  { title: '同比（较去年同期）', value: 'yoy' },
]
const periodOptions = [
  { title: '不指定（用参数里的 period）', value: 'none' },
  { title: '当天', value: 'current-day' },
  { title: '前一天', value: 'previous-day' },
  { title: '本周', value: 'current-week' },
  { title: '上一周', value: 'previous-week' },
  { title: '本月', value: 'current-month' },
  { title: '上个月', value: 'previous-month' },
]

/// Alerts need a scalar metric: series metrics (with a group field) are rejected by the API too.
const metricOptions = computed(() =>
  (metrics.value || [])
    .filter((metric) => !metric.groupBy)
    .map((metric) => ({ title: `${metric.name}（${metric.id}）`, value: metric.id })),
)

const filtered = computed(() =>
  projectFilter.value === '全部项目'
    ? alerts.value
    : alerts.value.filter((item) => (item.project || '默认项目') === projectFilter.value),
)

function formatNumber(value: any) {
  const number = Number(value)
  if (!Number.isFinite(number)) return String(value ?? '')
  return Number.isInteger(number) ? String(number) : String(Number(number.toFixed(3)))
}

function frequencyText(item: Alert) {
  if (item.frequency === 'daily') return `每天 ${item.time}`
  if (item.frequency === 'weekly') {
    return `每周${weekdayOptions.find((day) => day.value === item.dayOfWeek)?.title || ''} ${item.time}`
  }
  return `每月 ${item.dayOfMonth} 号 ${item.time}`
}

async function load() {
  loading.value = true
  error.value = ''
  try {
    const state = await apiFetch<any>('/api/state')
    metrics.value = state.metrics || []
    setProjectNames([
      ...(state.projects || []).map((project: any) => project?.name ?? project),
      ...(state.metrics || []).map((metric: any) => metric.project || '默认项目'),
    ])
    alerts.value = await apiFetch<Alert[]>('/api/alerts')
    try { status.value = await apiFetch<any>('/api/alerts/status') } catch { status.value = null }
  } catch (e: any) {
    error.value = e?.message || '加载失败'
  } finally {
    loading.value = false
  }
}

function resetForm() {
  form.value = {
    id: '',
    name: '',
    project: projectFilter.value !== '全部项目' ? projectFilter.value : '默认项目',
    metricId: '',
    operator: '>',
    threshold: 0,
    frequency: 'daily',
    dayOfWeek: 1,
    dayOfMonth: 1,
    time: '08:30',
    periodMode: 'none',
    compareMode: 'none',
    paramsText: '{}',
    emailsText: '',
    wecomText: '',
    notifyOnChangeOnly: true,
    enabled: true,
  }
  formError.value = ''
}

function openNew() {
  resetForm()
  dialogOpen.value = true
}

function openEdit(item: Alert) {
  form.value = {
    id: item.id,
    name: item.name,
    project: item.project || '默认项目',
    metricId: item.metricId,
    operator: item.operator || '>',
    threshold: item.threshold,
    frequency: item.frequency || 'daily',
    dayOfWeek: item.dayOfWeek || 1,
    dayOfMonth: item.dayOfMonth || 1,
    time: item.time || '08:30',
    periodMode: item.periodMode || 'none',
    compareMode: (item as any).compareMode || 'none',
    paramsText: JSON.stringify((item as any).params || {}, null, 2),
    emailsText: (item.emails || []).join('\n'),
    wecomText: (item.weComWebhooks || []).join('\n'),
    notifyOnChangeOnly: item.notifyOnChangeOnly !== false,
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
  if (!form.value.name.trim()) return (formError.value = '请填写告警名称')
  if (!form.value.metricId) return (formError.value = '请选择监控指标')

  let params: Record<string, string> = {}
  if (form.value.paramsText.trim()) {
    try {
      const parsed = JSON.parse(form.value.paramsText)
      if (parsed && typeof parsed === 'object' && !Array.isArray(parsed)) {
        params = Object.fromEntries(Object.entries(parsed).map(([key, value]) => [key, String(value ?? '')]))
      } else {
        return (formError.value = '参数必须是 JSON 对象')
      }
    } catch {
      return (formError.value = '参数 JSON 格式不正确')
    }
  }

  saving.value = true
  try {
    await apiFetch('/api/alerts', {
      method: 'POST',
      body: JSON.stringify({
        id: form.value.id || '',
        name: form.value.name.trim(),
        project: form.value.project,
        metricId: form.value.metricId,
        operator: form.value.operator,
        threshold: Number(form.value.threshold) || 0,
        frequency: form.value.frequency,
        dayOfWeek: form.value.dayOfWeek,
        dayOfMonth: form.value.dayOfMonth,
        time: form.value.time,
        periodMode: form.value.periodMode,
        compareMode: form.value.compareMode,
        params,
        emails: splitList(form.value.emailsText),
        weComWebhooks: splitList(form.value.wecomText),
        notifyOnChangeOnly: form.value.notifyOnChangeOnly,
        enabled: form.value.enabled,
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

async function toggle(item: Alert, value: boolean) {
  busy.value = item.id
  try {
    await apiFetch(`/api/alerts/${encodeURIComponent(item.id)}/toggle`, {
      method: 'POST',
      body: JSON.stringify({ enabled: value }),
    })
    item.enabled = value
  } catch (e: any) {
    alert(e?.message || '操作失败')
  } finally {
    busy.value = ''
  }
}

async function runNow(item: Alert) {
  busy.value = item.id
  notice.value = ''
  try {
    const res = await apiFetch<any>(`/api/alerts/${encodeURIComponent(item.id)}/run`, { method: 'POST' })
    notice.value = `${res.firing ? '已触发' : '未触发'}：${res.message}`
    await load()
  } catch (e: any) {
    alert(e?.message || '检测失败')
  } finally {
    busy.value = ''
  }
}

async function remove(item: Alert) {
  if (!confirm(`删除告警「${item.name}」？`)) return
  try {
    await apiFetch(`/api/alerts/${encodeURIComponent(item.id)}`, { method: 'DELETE' })
    await load()
  } catch (e: any) {
    alert(e?.message || '删除失败')
  }
}

onMounted(load)
</script>
