<template>
  <div class="rs-page agent-page">
    <div class="rs-page-header">
      <div>
        <h1 class="rs-page-title">{{ $t('AI 助手') }}</h1>
        <p class="rs-page-subtitle">
          {{ $t('用自然语言建模、解读指标和看板、生成模板初稿，或直接提问取数；数字始终由 ReportStudio 引擎计算。') }}
        </p>
      </div>
      <div class="rs-page-actions">
        <v-chip v-if="status?.configured && status.model" size="small" variant="tonal" color="primary">
          {{ status.model }}
        </v-chip>
        <v-btn
          variant="outlined"
          prepend-icon="mdi-delete-sweep-outline"
          :disabled="!messages.length || sending || historyLoading"
          @click="clearChat"
        >
          {{ $t('清空对话') }}
        </v-btn>
      </div>
    </div>

    <v-alert v-if="statusError" type="error" variant="tonal" class="mb-4">{{ statusError }}</v-alert>
    <v-alert v-else-if="status && !status.enabled" type="warning" variant="tonal" class="mb-4">
      {{ $t('AI 助手已关闭。') }}
    </v-alert>
    <v-alert v-else-if="status && !status.configured" type="info" variant="tonal" class="mb-4">
      <div class="font-weight-medium">{{ $t('AI 助手尚未配置模型') }}</div>
      <div class="text-body-2 mt-1">
        {{ $t('请配置环境变量 Agent__BaseUrl、Agent__ApiKey、Agent__Model 后重启服务。兼容 OpenAI Chat Completions 接口的服务均可使用。') }}
      </div>
    </v-alert>
    <v-alert v-if="historyError" type="warning" variant="tonal" class="mb-4">{{ historyError }}</v-alert>

    <v-card variant="outlined" class="agent-card">
      <div ref="scrollEl" class="agent-scroll">
        <div v-if="historyLoading" class="agent-history-loading">
          <v-progress-circular indeterminate size="22" width="2" color="primary" />
          <span>{{ $t('正在加载对话历史…') }}</span>
        </div>
        <div v-else-if="!messages.length" class="agent-welcome">
          <v-icon icon="mdi-robot-outline" size="44" color="primary" />
          <h2 class="agent-welcome-title">{{ $t('有什么可以帮你？') }}</h2>
          <p class="agent-welcome-text">
            {{ $t('可以让我查看工作区、分析数据、设计指标或表格、生成模板初稿。') }}
          </p>
          <div class="agent-suggestions">
            <button
              v-for="(item, index) in suggestions"
              :key="index"
              type="button"
              class="agent-suggestion"
              :disabled="!canSend"
              @click="send(t(item.prompt))"
            >
              <v-icon :icon="item.icon" size="18" />
              <span>{{ $t(item.title) }}</span>
            </button>
          </div>
        </div>

        <div
          v-for="msg in messages"
          :key="msg.id"
          class="agent-msg"
          :class="'agent-msg-' + msg.role"
        >
          <div class="agent-avatar" :class="'agent-avatar-' + msg.role">
            <v-icon :icon="msg.role === 'user' ? 'mdi-account-outline' : 'mdi-robot-outline'" size="18" />
          </div>
          <div class="agent-bubble">
            <template v-if="msg.role === 'user'">
              <div class="agent-user-text">{{ msg.content }}</div>
            </template>
            <template v-else>
              <div v-if="msg.pending" class="agent-thinking">
                <v-progress-circular indeterminate size="16" width="2" />
                <span>{{ $t('正在思考并调用工具…') }}</span>
              </div>
              <div v-if="msg.content" class="agent-answer" v-html="renderMarkdown(msg.content)"></div>
              <div v-if="msg.steps?.length" class="agent-steps">
                <details
                  v-for="(step, stepIndex) in msg.steps"
                  :key="stepIndex"
                  class="agent-step"
                  :class="{ 'agent-step-error': step.status === 'error' }"
                >
                  <summary>
                    <v-icon
                      :icon="step.status === 'error' ? 'mdi-alert-circle-outline' : 'mdi-check-circle-outline'"
                      size="16"
                      :color="step.status === 'error' ? 'error' : 'success'"
                    />
                    <span class="agent-step-title">{{ $t(step.title || step.name) }}</span>
                    <span v-if="step.summary" class="agent-step-summary">{{ step.summary }}</span>
                  </summary>
                  <div class="agent-step-body">
                    <div class="agent-step-label">{{ $t('参数') }}</div>
                    <pre>{{ pretty(step.arguments) }}</pre>
                    <template v-if="step.result !== undefined && step.result !== null">
                      <div class="agent-step-label">{{ $t('结果') }}</div>
                      <pre>{{ pretty(step.result) }}</pre>
                    </template>
                  </div>
                </details>
              </div>

              <div v-for="artifact in msg.artifacts || []" :key="artifact.id" class="agent-artifact">
                <template v-if="artifact.kind === 'definitionDraft'">
                  <div class="artifact-head">
                    <v-icon icon="mdi-pencil-ruler-outline" size="18" color="primary" />
                    <div class="artifact-title">{{ artifact.title }}</div>
                    <v-chip size="x-small" variant="tonal" color="primary">
                      {{ $t(definitionKindLabel(artifact.data?.definitionKind)) }}
                    </v-chip>
                  </div>
                  <div v-if="artifact.summary" class="artifact-summary">{{ artifact.summary }}</div>
                  <details class="artifact-details">
                    <summary>{{ $t('查看定义 JSON') }}</summary>
                    <pre>{{ pretty(artifact.data?.definition) }}</pre>
                  </details>
                  <div class="artifact-actions">
                    <v-btn
                      size="small"
                      color="primary"
                      variant="flat"
                      :loading="!!artifactState[artifact.id]?.busy"
                      :disabled="!!artifactState[artifact.id]?.ok"
                      @click="saveDefinition(artifact)"
                    >
                      {{ $t('确认并保存') }}
                    </v-btn>
                    <span v-if="artifactState[artifact.id]?.ok" class="artifact-ok">
                      <v-icon icon="mdi-check-circle-outline" size="16" />
                      {{ artifactState[artifact.id]?.message }}
                      <router-link :to="artifactState[artifact.id]?.link || '/'">{{ $t('去查看') }}</router-link>
                    </span>
                    <span v-else-if="artifactState[artifact.id]?.ok === false" class="artifact-fail">
                      {{ artifactState[artifact.id]?.message }}
                    </span>
                  </div>
                </template>

                <template v-else-if="artifact.kind === 'templateDraft'">
                  <div class="artifact-head">
                    <v-icon icon="mdi-file-word-outline" size="18" color="primary" />
                    <div class="artifact-title">{{ artifact.title }}</div>
                    <v-chip size="x-small" variant="tonal" color="teal">
                      {{ (artifact.data?.format || '').toUpperCase() }}
                    </v-chip>
                  </div>
                  <div v-if="artifact.summary" class="artifact-summary">{{ artifact.summary }}</div>
                  <div class="text-caption rs-muted">
                    {{ artifact.data?.fileName }} · {{ artifact.data?.bytes }} bytes
                  </div>
                  <details v-if="artifact.data?.format === 'html'" class="artifact-details">
                    <summary>{{ $t('查看 HTML 初稿') }}</summary>
                    <pre>{{ artifact.data?.content }}</pre>
                  </details>
                  <div class="artifact-actions">
                    <v-btn
                      size="small"
                      variant="outlined"
                      prepend-icon="mdi-download-outline"
                      @click="downloadTemplateDraft(artifact)"
                    >
                      {{ $t('下载初稿') }}
                    </v-btn>
                    <v-btn
                      size="small"
                      color="primary"
                      variant="flat"
                      :loading="!!artifactState[artifact.id]?.busy"
                      :disabled="!!artifactState[artifact.id]?.ok"
                      @click="saveTemplateDraft(artifact)"
                    >
                      {{ $t('保存为模板') }}
                    </v-btn>
                    <span v-if="artifactState[artifact.id]?.ok" class="artifact-ok">
                      <v-icon icon="mdi-check-circle-outline" size="16" />
                      {{ artifactState[artifact.id]?.message }}
                      <router-link to="/templates">{{ $t('去模板列表') }}</router-link>
                    </span>
                    <span v-else-if="artifactState[artifact.id]?.ok === false" class="artifact-fail">
                      {{ artifactState[artifact.id]?.message }}
                    </span>
                  </div>
                </template>

                <template v-else-if="artifact.kind === 'dataResult'">
                  <div class="artifact-head">
                    <v-icon icon="mdi-table-large" size="18" color="primary" />
                    <div class="artifact-title">{{ artifact.title || $t('查询结果') }}</div>
                  </div>
                  <div v-if="artifact.summary" class="artifact-summary">{{ artifact.summary }}</div>
                  <div v-if="artifact.data?.sql" class="agent-sql"><code>{{ artifact.data.sql }}</code></div>
                  <div v-if="artifact.data?.rows?.length" class="agent-table-wrap">
                    <table class="agent-data-table">
                      <thead>
                        <tr>
                          <th v-for="column in artifact.data.columns || []" :key="column.name">{{ column.name }}</th>
                        </tr>
                      </thead>
                      <tbody>
                        <tr v-for="(row, rowIndex) in artifact.data.rows" :key="rowIndex">
                          <td v-for="(cell, cellIndex) in row" :key="cellIndex">{{ displayValue(cell) }}</td>
                        </tr>
                      </tbody>
                    </table>
                  </div>
                  <div v-else class="text-caption rs-muted">{{ $t('查询没有返回行。') }}</div>
                  <div v-if="artifact.data?.truncated" class="text-caption rs-muted mt-1">
                    {{ $t('结果已截断。') }}
                  </div>
                </template>
              </div>

              <div v-if="msg.truncated" class="agent-truncated text-caption">
                {{ $t('已达到最大工具调用轮数，结果可能不完整。') }}
              </div>
              <div v-if="msg.error" class="agent-error">{{ msg.error }}</div>
            </template>
          </div>
        </div>
      </div>

      <div class="agent-composer">
        <v-textarea
          v-model="input"
          :placeholder="$t('例如：上周哪个站点不合格最多？请用查询验证。')"
          rows="1"
          auto-grow
          max-rows="6"
          variant="outlined"
          density="comfortable"
          hide-details
          :disabled="!canSend"
          @keydown.enter.exact.prevent="send()"
        />
        <v-btn
          color="primary"
          variant="flat"
          prepend-icon="mdi-send-outline"
          :loading="sending"
          :disabled="!canSend || !input.trim()"
          @click="send()"
        >
          {{ $t('发送') }}
        </v-btn>
      </div>
    </v-card>

    <div class="agent-footnote text-caption rs-muted">
      {{ $t('AI 可能会出错，请核对结果；助手会把完成任务所需的定义与数据预览发送给你配置的模型服务。') }}
    </div>
  </div>
</template>

<script setup lang="ts">
import { computed, nextTick, onMounted, reactive, ref } from 'vue'
import { apiFetch } from '../lib/api'
import { renderMarkdown } from '../lib/markdown'
import { locale, t } from '../i18n'

type AgentStatus = {
  enabled: boolean
  configured: boolean
  model?: string
  baseUrl?: string
  maxSteps?: number
  apiKeyConfigured?: boolean
  maxStoredTurns?: number
  historyEnabled?: boolean
}

type AgentStep = {
  name: string
  title?: string
  status?: string
  summary?: string
  arguments?: any
  result?: any
}

type AgentArtifact = {
  id: string
  kind: string
  title?: string
  summary?: string
  data?: any
}

type AgentTurnResponse = {
  reply: string
  steps?: AgentStep[]
  artifacts?: AgentArtifact[]
  model?: string
  sessionId?: string
  truncated?: boolean
  elapsedMs?: number
}

type ChatMessage = {
  id: number
  role: 'user' | 'assistant'
  content: string
  steps?: AgentStep[]
  artifacts?: AgentArtifact[]
  pending?: boolean
  error?: string
  truncated?: boolean
}

type AgentHistoryMessage = {
  role: 'user' | 'assistant'
  content: string
  steps?: AgentStep[]
  artifacts?: AgentArtifact[]
  truncated?: boolean
}

type AgentHistoryResponse = {
  enabled?: boolean
  maxStoredTurns?: number
  sessionId?: string
  updatedAt?: string
  messages?: AgentHistoryMessage[]
}

type ArtifactState = { busy?: boolean; ok?: boolean; message?: string; link?: string }

const status = ref<AgentStatus | null>(null)
const statusError = ref('')
const historyError = ref('')
const historyLoading = ref(true)
const maxStoredTurns = ref(20)
const messages = ref<ChatMessage[]>([])
const input = ref('')
const sending = ref(false)
const scrollEl = ref<HTMLElement | null>(null)
const artifactState = reactive<Record<string, ArtifactState>>({})
let nextMessageId = 1

/// Stable per-conversation id sent as the provider's session header (e.g. x-opencode-session).
/// It is regenerated when the conversation is cleared.
function newSessionId() {
  const bytes = new Uint8Array(16)
  if (typeof crypto !== 'undefined' && typeof crypto.getRandomValues === 'function') {
    crypto.getRandomValues(bytes)
  } else {
    for (let i = 0; i < bytes.length; i++) bytes[i] = Math.floor(Math.random() * 256)
  }
  return 'ses_' + Array.from(bytes, (byte) => byte.toString(16).padStart(2, '0')).join('')
}
const sessionId = ref(newSessionId())

const suggestions = [
  {
    icon: 'mdi-database-search-outline',
    title: '分析我的工作区，推荐适合的指标和图表',
    prompt: '请先查看我的工作区和现有数据源，推荐 3 个适合建模或可视化的分析方向，并说明理由。',
  },
  {
    icon: 'mdi-pencil-ruler-outline',
    title: '用自然语言建模：按站点统计不合格数',
    prompt: '请查看我的数据源，设计一个按站点统计不合格数量的指标或表格；先验证，再给出可保存的草稿。',
  },
  {
    icon: 'mdi-chart-line',
    title: '解读最近的指标变化并给出图表建议',
    prompt: '请查看现有度量值和数据源，找出可以对比时间变化或分类差异的指标，解释可能的变化原因，并给出图表建议。',
  },
  {
    icon: 'mdi-table-search',
    title: '临时取数：上周哪个站点不合格最多？',
    prompt: '上周哪个站点不合格最多？请用查询验证，并说明时间范围和依据。',
  },
  {
    icon: 'mdi-file-word-outline',
    title: '生成一个 HTML 报告模板初稿',
    prompt: '请根据我工作区现有的指标和表格，生成一个结构清晰、可直接使用的 HTML 月度报告模板初稿。',
  },
  {
    icon: 'mdi-file-document-edit-outline',
    title: '生成一个 DOCX 报告模板初稿',
    prompt: '请根据我工作区现有的指标和表格，生成一个结构清晰、可直接使用的 DOCX 月度报告模板初稿。',
  },
]

const canSend = computed(
  () => !!status.value?.enabled && !!status.value?.configured && !sending.value && !historyLoading.value,
)

const definitionEndpoints: Record<string, string> = {
  metric: '/api/metrics',
  table: '/api/tables',
  datasource: '/api/datasources',
  dashboard: '/api/dashboards',
}

const definitionLinks: Record<string, string> = {
  metric: '/metrics',
  table: '/tables',
  datasource: '/datasources',
  dashboard: '/dashboards',
}

function definitionKindLabel(kind?: string) {
  if (kind === 'metric') return '度量值'
  if (kind === 'table') return '表格'
  if (kind === 'datasource') return '数据源'
  if (kind === 'dashboard') return '看板'
  return kind || ''
}

function pretty(value: any) {
  if (value === undefined || value === null) return ''
  try {
    return JSON.stringify(value, null, 2)
  } catch {
    return String(value)
  }
}

function displayValue(value: any) {
  if (value === null || value === undefined) return '—'
  if (typeof value === 'object') {
    try {
      return JSON.stringify(value)
    } catch {
      return String(value)
    }
  }
  return String(value)
}

function setArtifact(id: string, patch: ArtifactState) {
  artifactState[id] = { ...(artifactState[id] || {}), ...patch }
}

function base64ToBytes(value: string): Uint8Array {
  const binary = atob(value)
  const bytes = new Uint8Array(binary.length)
  for (let i = 0; i < binary.length; i++) bytes[i] = binary.charCodeAt(i)
  return bytes
}

async function loadStatus() {
  try {
    status.value = await apiFetch<AgentStatus>('/api/agent/status')
    if (typeof status.value?.maxStoredTurns === 'number') maxStoredTurns.value = status.value.maxStoredTurns
  } catch (e: any) {
    statusError.value = e?.message || t('加载失败')
  }
}

async function loadHistory() {
  historyLoading.value = true
  historyError.value = ''
  try {
    const history = await apiFetch<AgentHistoryResponse>('/api/agent/history')
    if (typeof history.maxStoredTurns === 'number') maxStoredTurns.value = history.maxStoredTurns
    if (Array.isArray(history.messages)) {
      messages.value = history.messages
        .filter((message) => message && (message.role === 'user' || message.role === 'assistant'))
        .map((message) => ({
          id: nextMessageId++,
          role: message.role as 'user' | 'assistant',
          content: message.content || '',
          steps: message.steps || [],
          artifacts: message.artifacts || [],
          truncated: !!message.truncated,
        }))
    }
    if (history.sessionId) sessionId.value = history.sessionId
  } catch (e: any) {
    historyError.value = e?.message || t('加载对话历史失败')
  } finally {
    historyLoading.value = false
  }
}

async function scrollToBottom() {
  await nextTick()
  const element = scrollEl.value
  if (element) element.scrollTop = element.scrollHeight
}

async function clearChat() {
  if (sending.value || historyLoading.value) return
  try {
    await apiFetch('/api/agent/history', { method: 'DELETE' })
  } catch (e: any) {
    historyError.value = e?.message || t('清空对话失败')
    return
  }
  historyError.value = ''
  messages.value = []
  sessionId.value = newSessionId()
  for (const key of Object.keys(artifactState)) delete artifactState[key]
}

async function send(preset?: string) {
  const text = (preset ?? input.value).trim()
  if (!text || sending.value || !canSend.value) return

  const history = messages.value
    .filter((message) => message.role === 'user' || (message.role === 'assistant' && !!message.content && !message.pending && !message.error))
    .map((message) => ({ role: message.role, content: message.content }))
    .slice(-12)

  messages.value.push({ id: nextMessageId++, role: 'user', content: text })
  input.value = ''
  messages.value.push({ id: nextMessageId++, role: 'assistant', content: '', steps: [], artifacts: [], pending: true })
  const assistantIndex = messages.value.length - 1
  sending.value = true
  await scrollToBottom()

  try {
    const response = await apiFetch<AgentTurnResponse>('/api/agent/chat', {
      method: 'POST',
      body: JSON.stringify({ prompt: text, history, sessionId: sessionId.value }),
    })
    if (response.sessionId) sessionId.value = response.sessionId
    messages.value[assistantIndex] = {
      ...messages.value[assistantIndex],
      pending: false,
      content: response.reply || '',
      steps: response.steps || [],
      artifacts: response.artifacts || [],
      truncated: !!response.truncated,
    }
    // Mirror the server-side history cap so the transcript shown now matches what is reloaded.
    if (maxStoredTurns.value > 0) {
      const limit = maxStoredTurns.value * 2
      if (messages.value.length > limit) messages.value = messages.value.slice(messages.value.length - limit)
    }
    historyError.value = ''
  } catch (e: any) {
    messages.value[assistantIndex] = {
      ...messages.value[assistantIndex],
      pending: false,
      error: e?.message || t('请求失败，请稍后重试。'),
    }
  } finally {
    sending.value = false
    await scrollToBottom()
  }
}

async function saveDefinition(artifact: AgentArtifact) {
  const kind = artifact.data?.definitionKind
  const endpoint = definitionEndpoints[kind]
  if (!endpoint || !artifact.data?.definition) return
  setArtifact(artifact.id, { busy: true, message: '' })
  try {
    await apiFetch(endpoint, { method: 'POST', body: JSON.stringify(artifact.data.definition) })
    setArtifact(artifact.id, {
      busy: false,
      ok: true,
      message: t('已保存'),
      link: definitionLinks[kind] || '/',
    })
  } catch (e: any) {
    setArtifact(artifact.id, { busy: false, ok: false, message: e?.message || t('保存失败') })
  }
}

function downloadTemplateDraft(artifact: AgentArtifact) {
  const data = artifact.data || {}
  const format = data.format || 'html'
  let blob: Blob
  if (format === 'html') {
    blob = new Blob([data.content || ''], { type: 'text/html;charset=utf-8' })
  } else {
    blob = new Blob([base64ToBytes(data.base64 || '')], {
      type: 'application/vnd.openxmlformats-officedocument.wordprocessingml.document',
    })
  }
  const url = URL.createObjectURL(blob)
  const link = document.createElement('a')
  link.href = url
  link.download = data.fileName || `draft.${format}`
  document.body.appendChild(link)
  link.click()
  link.remove()
  URL.revokeObjectURL(url)
}

async function saveTemplateDraft(artifact: AgentArtifact) {
  const data = artifact.data || {}
  const format = data.format || 'html'
  setArtifact(artifact.id, { busy: true, message: '' })
  try {
    const bytes =
      format === 'html'
        ? new TextEncoder().encode(data.content || '')
        : base64ToBytes(data.base64 || '')
    const mime =
      format === 'html'
        ? 'text/html;charset=utf-8'
        : 'application/vnd.openxmlformats-officedocument.wordprocessingml.document'
    const file = new File([bytes], data.fileName || `draft.${format}`, { type: mime })
    const form = new FormData()
    form.append('file', file)
    form.append('name', artifact.title || data.fileName || 'template-draft')
    form.append('project', data.project || '默认项目')
    const response = await fetch('/api/templates/upload', {
      method: 'POST',
      body: form,
      credentials: 'include',
      headers: { 'Accept-Language': locale.value },
    })
    let payload: any = null
    try {
      const text = await response.text()
      payload = text ? JSON.parse(text) : null
    } catch {
      payload = null
    }
    if (!response.ok) throw new Error(payload?.error || payload?.message || t('保存失败'))
    setArtifact(artifact.id, { busy: false, ok: true, message: t('已保存为模板'), link: '/templates' })
  } catch (e: any) {
    setArtifact(artifact.id, { busy: false, ok: false, message: e?.message || t('保存失败') })
  }
}

onMounted(async () => {
  await Promise.all([loadStatus(), loadHistory()])
  await scrollToBottom()
})
</script>

<style scoped>
.agent-card {
  display: flex;
  flex-direction: column;
  overflow: hidden;
}

.agent-scroll {
  min-height: 430px;
  max-height: calc(100vh - 330px);
  overflow-y: auto;
  padding: 20px;
  background: var(--rs-bg-light);
}

.agent-history-loading {
  display: flex;
  align-items: center;
  justify-content: center;
  gap: 9px;
  min-height: 180px;
  color: var(--rs-text-secondary);
  font-size: 0.88rem;
}

.agent-welcome {
  display: flex;
  flex-direction: column;
  align-items: center;
  text-align: center;
  padding: 22px 12px 8px;
}

.agent-welcome-title {
  margin: 10px 0 4px;
  font-size: 1.25rem;
  font-weight: 600;
  color: var(--rs-text-primary);
}

.agent-welcome-text {
  margin: 0 0 16px;
  font-size: 0.9rem;
  color: var(--rs-text-secondary);
}

.agent-suggestions {
  display: flex;
  flex-wrap: wrap;
  justify-content: center;
  gap: 10px;
  max-width: 860px;
}

.agent-suggestion {
  display: inline-flex;
  align-items: center;
  gap: 7px;
  padding: 9px 13px;
  border: 1px solid var(--rs-border-light);
  border-radius: 10px;
  background: var(--rs-surface);
  color: var(--rs-text-regular);
  font-size: 0.86rem;
  line-height: 1.35;
  text-align: left;
  cursor: pointer;
  transition:
    border-color 0.15s ease,
    color 0.15s ease,
    transform 0.15s ease;
}

.agent-suggestion:hover:not(:disabled) {
  border-color: var(--rs-primary);
  color: var(--rs-primary);
  transform: translateY(-1px);
}

.agent-suggestion:disabled {
  opacity: 0.55;
  cursor: not-allowed;
}

.agent-msg {
  display: flex;
  align-items: flex-start;
  gap: 10px;
  margin-bottom: 18px;
}

.agent-msg-user {
  flex-direction: row-reverse;
}

.agent-avatar {
  display: flex;
  align-items: center;
  justify-content: center;
  flex: 0 0 30px;
  width: 30px;
  height: 30px;
  border-radius: 50%;
  background: var(--rs-primary-light);
  color: var(--rs-primary);
}

.agent-avatar-user {
  background: var(--rs-border-light);
  color: var(--rs-text-regular);
}

.agent-bubble {
  min-width: 0;
  max-width: min(860px, calc(100% - 44px));
  padding: 12px 15px;
  border: 1px solid var(--rs-border-lighter);
  border-radius: 12px;
  background: var(--rs-surface);
  color: var(--rs-text-primary);
  overflow-wrap: anywhere;
}

.agent-msg-user .agent-bubble {
  border-color: var(--rs-primary-border);
  background: var(--rs-primary-lighter);
}

.agent-user-text {
  white-space: pre-wrap;
  line-height: 1.6;
}

.agent-thinking {
  display: flex;
  align-items: center;
  gap: 8px;
  color: var(--rs-text-secondary);
  font-size: 0.88rem;
  padding: 2px 0;
}

.agent-answer {
  font-size: 0.93rem;
  line-height: 1.65;
}

.agent-answer :deep(p) {
  margin: 0 0 8px;
}

.agent-answer :deep(p:last-child) {
  margin-bottom: 0;
}

.agent-answer :deep(h1),
.agent-answer :deep(h2),
.agent-answer :deep(h3),
.agent-answer :deep(h4) {
  margin: 12px 0 6px;
  line-height: 1.35;
  font-weight: 600;
}

.agent-answer :deep(h1) {
  font-size: 1.12rem;
}
.agent-answer :deep(h2) {
  font-size: 1.04rem;
}
.agent-answer :deep(h3),
.agent-answer :deep(h4) {
  font-size: 0.96rem;
}

.agent-answer :deep(ul),
.agent-answer :deep(ol) {
  margin: 4px 0 8px;
  padding-left: 22px;
}

.agent-answer :deep(li) {
  margin: 3px 0;
}

.agent-answer :deep(code) {
  padding: 1px 5px;
  border-radius: 4px;
  background: var(--rs-bg-light);
  font-size: 0.86em;
  font-family: Consolas, 'SFMono-Regular', Menlo, monospace;
}

.agent-answer :deep(pre.md-code) {
  margin: 8px 0;
  padding: 10px 12px;
  border-radius: 8px;
  background: var(--rs-bg-light);
  overflow-x: auto;
  font-size: 0.82rem;
  line-height: 1.5;
}

.agent-answer :deep(pre.md-code code) {
  padding: 0;
  background: transparent;
  font-size: inherit;
}

.agent-answer :deep(.md-table-wrap) {
  margin: 8px 0;
  overflow-x: auto;
}

.agent-answer :deep(table) {
  border-collapse: collapse;
  font-size: 0.84rem;
  min-width: 50%;
}

.agent-answer :deep(th),
.agent-answer :deep(td) {
  padding: 6px 10px;
  border: 1px solid var(--rs-border-light);
  text-align: left;
  white-space: nowrap;
}

.agent-answer :deep(th) {
  background: var(--rs-bg-light);
  font-weight: 600;
}

.agent-steps {
  margin-top: 10px;
  display: flex;
  flex-direction: column;
  gap: 5px;
}

.agent-step {
  border: 1px solid var(--rs-border-lighter);
  border-radius: 8px;
  background: var(--rs-bg-light);
  font-size: 0.82rem;
}

.agent-step > summary {
  display: flex;
  align-items: center;
  gap: 6px;
  padding: 7px 10px;
  cursor: pointer;
  list-style: none;
  color: var(--rs-text-regular);
}

.agent-step > summary::-webkit-details-marker {
  display: none;
}

.agent-step-title {
  font-weight: 600;
  flex-shrink: 0;
}

.agent-step-summary {
  color: var(--rs-text-secondary);
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}

.agent-step-error > summary {
  color: var(--rs-danger);
}

.agent-step-body {
  padding: 0 10px 10px;
}

.agent-step-label {
  margin: 6px 0 3px;
  font-size: 0.75rem;
  color: var(--rs-text-secondary);
}

.agent-step-body pre,
.artifact-details pre {
  margin: 0;
  padding: 9px 10px;
  max-height: 280px;
  overflow: auto;
  border-radius: 6px;
  background: var(--rs-surface);
  color: var(--rs-text-regular);
  font-size: 0.78rem;
  line-height: 1.5;
  white-space: pre-wrap;
  word-break: break-word;
}

.agent-artifact {
  margin-top: 10px;
  padding: 11px 12px;
  border: 1px solid var(--rs-border-light);
  border-left: 3px solid var(--rs-primary);
  border-radius: 8px;
  background: var(--rs-surface);
}

.artifact-head {
  display: flex;
  align-items: center;
  gap: 7px;
  flex-wrap: wrap;
}

.artifact-title {
  font-weight: 600;
  font-size: 0.93rem;
}

.artifact-summary {
  margin-top: 4px;
  color: var(--rs-text-secondary);
  font-size: 0.83rem;
  white-space: pre-wrap;
}

.artifact-details {
  margin-top: 7px;
  font-size: 0.82rem;
}

.artifact-details > summary {
  cursor: pointer;
  color: var(--rs-primary);
}

.artifact-details pre {
  margin-top: 6px;
  background: var(--rs-bg-light);
}

.artifact-actions {
  display: flex;
  align-items: center;
  gap: 9px;
  flex-wrap: wrap;
  margin-top: 9px;
}

.artifact-ok {
  display: inline-flex;
  align-items: center;
  gap: 4px;
  font-size: 0.82rem;
  color: var(--rs-success);
}

.artifact-ok a {
  color: var(--rs-primary);
  text-decoration: underline;
}

.artifact-fail {
  font-size: 0.82rem;
  color: var(--rs-danger);
  white-space: pre-wrap;
}

.agent-sql {
  margin-top: 6px;
  padding: 7px 9px;
  border-radius: 6px;
  background: var(--rs-bg-light);
  font-size: 0.78rem;
  overflow-x: auto;
  white-space: pre-wrap;
  word-break: break-word;
}

.agent-sql code {
  font-family: Consolas, 'SFMono-Regular', Menlo, monospace;
}

.agent-table-wrap {
  margin-top: 8px;
  overflow-x: auto;
  max-height: 340px;
  border: 1px solid var(--rs-border-lighter);
  border-radius: 6px;
}

.agent-data-table {
  width: 100%;
  border-collapse: collapse;
  font-size: 0.82rem;
}

.agent-data-table th,
.agent-data-table td {
  padding: 6px 10px;
  border-bottom: 1px solid var(--rs-border-lighter);
  text-align: left;
  white-space: nowrap;
}

.agent-data-table th {
  position: sticky;
  top: 0;
  background: var(--rs-bg-light);
  font-weight: 600;
  color: var(--rs-text-regular);
}

.agent-data-table tr:last-child td {
  border-bottom: none;
}

.agent-truncated {
  margin-top: 8px;
  color: var(--rs-warning);
}

.agent-error {
  margin-top: 8px;
  padding: 8px 10px;
  border-radius: 6px;
  background: var(--rs-danger-light);
  color: var(--rs-danger);
  font-size: 0.85rem;
  white-space: pre-wrap;
}

.agent-composer {
  display: flex;
  align-items: flex-end;
  gap: 10px;
  padding: 13px 16px;
  border-top: 1px solid var(--rs-border-lighter);
  background: var(--rs-surface);
}

.agent-composer > :first-child {
  flex: 1 1 auto;
}

.agent-footnote {
  margin-top: 9px;
  line-height: 1.5;
}

@media (max-width: 700px) {
  .agent-scroll {
    min-height: 360px;
    max-height: calc(100vh - 300px);
    padding: 14px;
  }

  .agent-composer {
    padding: 10px 12px;
  }

  .agent-composer .v-btn {
    min-width: 44px;
    padding: 0 12px;
  }
}
</style>
