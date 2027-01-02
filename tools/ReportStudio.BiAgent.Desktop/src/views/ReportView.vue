<template>
  <div class="report-page d-flex flex-column">
    <header class="report-header">
      <div>
        <div class="page-title">报告</div>
        <div class="page-desc">一句话描述你要的报告，Agent 会自主探索数据库与知识库、建模核对数据，并产出 HTML + DOCX</div>
      </div>
      <div class="d-flex align-center ga-2">
        <v-select
          v-model="sessionPick"
          :items="sessionItems"
          label="历史会话"
          density="compact"
          variant="outlined"
          hide-details
          style="min-width: 260px"
          @update:model-value="onPickSession"
        />
        <v-btn variant="tonal" prepend-icon="mdi-plus" @click="newChat">新对话</v-btn>
      </div>
    </header>

    <v-alert v-if="settings && !settings.configured" type="info" variant="tonal" density="compact" class="mb-3" border="start">
      <template v-if="enterprise">
        企业服务器尚未配置模型：请联系租户管理员在服务端配置对话模型与 Embedding 模型。
      </template>
      <template v-else>
        还没有配置模型：请先到 <router-link to="/settings" class="font-weight-bold">设置</router-link> 填写模型 Base URL、API Key 与模型名称。
      </template>
    </v-alert>
    <v-alert v-if="errorText" type="error" variant="tonal" density="compact" class="mb-3 closable" @click:close="errorText = ''">
      {{ errorText }}
    </v-alert>

    <div ref="thread" class="thread scroll-thin">
      <div v-if="messages.length === 0" class="empty-state">
        <div class="empty-logo"><v-icon size="34" icon="mdi-chart-box-plus-outline" /></div>
        <div class="empty-title">出个什么报告？</div>
        <div class="empty-desc">
          用一句话描述目标，例如「出个 2026 年 1 月销售分析报告」。Agent 会先查知识库、探索数据库，再给出计划并生成报告文件。
        </div>
        <div class="d-flex flex-wrap ga-2 justify-center mt-4">
          <v-chip v-for="sample in samples" :key="sample" variant="tonal" color="primary" @click="prompt = sample">{{ sample }}</v-chip>
        </div>
      </div>

      <v-card v-if="enterprise && pendingApprovals.length > 0" variant="outlined" class="mb-3 pending-card">
        <v-card-title class="text-subtitle-2 d-flex align-center ga-2">
          <v-icon size="18" color="warning" icon="mdi-shield-alert-outline" />
          待审批工具调用（{{ pendingApprovals.length }}）
          <v-spacer />
          <v-btn size="x-small" variant="text" :loading="approvalsLoading" @click="loadPendingApprovals">刷新</v-btn>
        </v-card-title>
        <v-card-text class="pt-0">
          <div v-for="item in pendingApprovals" :key="item.id" class="pending-row">
            <div class="pending-info">
              <div class="text-body-2">
                {{ item.pendingToolTitle || item.pendingToolName }}
                <span class="muted mono text-caption">{{ item.pendingToolName }}</span>
              </div>
              <div class="text-caption muted">{{ item.prompt }}</div>
              <div v-if="item.pendingToolArguments" class="text-caption mono pending-args">{{ item.pendingToolArguments }}</div>
            </div>
            <div class="d-flex ga-1 align-center">
              <v-btn size="small" color="primary" variant="tonal" :loading="approvalBusy === item.id" @click="decideApproval(item, true)">批准</v-btn>
              <v-btn size="small" color="error" variant="text" :disabled="approvalBusy === item.id" @click="decideApproval(item, false)">拒绝</v-btn>
            </div>
          </div>
        </v-card-text>
      </v-card>

      <div v-for="message in messages" :key="message.key" class="message-row" :class="message.role">
        <template v-if="message.role === 'user'">
          <div class="user-bubble">{{ message.content }}</div>
        </template>
        <template v-else>
          <div class="assistant-block">
            <div class="brand-logo assistant-avatar">BI</div>
            <div class="assistant-content">
              <div v-if="message.run" class="d-flex align-center ga-2 mb-2 flex-wrap">
                <v-chip size="small" variant="tonal" :color="runStatusColor(message.run.status)">{{ runStatusLabel(message.run.status) }}</v-chip>
                <span class="text-caption muted">{{ formatTime(message.run.createdAt) }}</span>
                <span v-if="message.run.truncated" class="text-caption text-warning">达到工具调用上限</span>
                <v-btn
                  v-if="message.run.status === 'running' || message.run.status === 'queued' || message.run.status === 'awaiting_approval'"
                  size="x-small"
                  variant="text"
                  color="error"
                  @click="cancelRunFor(message)"
                >
                  取消任务
                </v-btn>
              </div>

              <RunTrace v-if="message.run" :run="message.run" class="mb-3" />

              <v-alert
                v-if="message.run && message.run.status === 'awaiting_approval'"
                type="warning"
                variant="tonal"
                density="compact"
                class="mb-3"
                border="start"
              >
                <div class="font-weight-medium">
                  等待管理员审批工具调用：{{ message.run.pendingToolTitle || message.run.pendingToolName || '写工具' }}
                </div>
                <div v-if="message.run.pendingToolReason" class="text-caption">{{ message.run.pendingToolReason }}</div>
                <div v-if="message.run.pendingToolArguments" class="text-caption mono pending-args">{{ message.run.pendingToolArguments }}</div>
                <div class="text-caption mt-1">
                  请通知租户所有者或数据管理员批准；管理员可在上方「待审批工具调用」区域处理，审批后任务会自动继续。
                </div>
              </v-alert>

              <PlanCard
                v-if="message.run && message.run.status === 'awaiting_confirmation' && message.run.plan"
                :plan="message.run.plan"
                :busy="planBusyKey === message.run.id ? planBusy : ''"
                class="mb-3"
                @confirm="confirmPlanFor(message, true)"
                @revise="(feedback) => revisePlanFor(message, feedback)"
                @cancel="cancelRunFor(message)"
              />

              <v-alert v-if="message.run?.error" type="error" variant="tonal" density="compact" class="mb-2">{{ message.run.error }}</v-alert>

              <div v-if="message.content" class="assistant-bubble markdown-body" v-html="renderMarkdown(message.content)" />
              <div v-else-if="message.run && !isTerminalStatus(message.run.status)" class="thinking muted">
                {{
                  message.run.status === 'awaiting_confirmation'
                    ? '等待你确认报告计划…'
                    : message.run.status === 'awaiting_approval'
                      ? '等待管理员审批工具调用…'
                      : '正在分析数据并生成报告…'
                }}
              </div>

              <template v-if="message.run && message.run.outputs.length > 0">
                <div class="outputs-title"><v-icon size="16" icon="mdi-package-variant-closed" /> 报告文件</div>
                <OutputList :run-id="message.run.id" :outputs="message.run.outputs" @preview="(file) => previewFromMessage(message, file)" />
              </template>

              <div v-if="message.run && message.run.outputs.length > 0" class="text-caption muted mt-2">
                输出目录：<span class="mono">{{ message.run.outputDir }}</span>
              </div>
            </div>
          </div>
        </template>
      </div>
    </div>

    <footer class="composer-wrap">
      <v-card variant="flat" border class="composer">
        <v-textarea
          v-model="prompt"
          rows="1"
          auto-grow
          max-rows="6"
          placeholder="一句话描述报告，例如：出个 2026年1月销售分析报告"
          hide-details
          variant="plain"
          :disabled="sending"
          @keydown="onKeydown"
        />
        <div class="composer-bar">
          <v-btn-toggle v-model="autonomy" density="compact" variant="outlined" divided mandatory color="primary">
            <v-btn value="auto" size="small" prepend-icon="mdi-flash-outline">全自动</v-btn>
            <v-btn value="confirm-plan" size="small" prepend-icon="mdi-clipboard-check-outline">计划确认</v-btn>
          </v-btn-toggle>
          <v-chip-group v-model="formats" multiple column selected-class="text-primary">
            <v-chip v-for="format in formatOptions" :key="format" :value="format" size="small" variant="outlined" filter>
              {{ formatLabel(format) }}
            </v-chip>
          </v-chip-group>
          <v-spacer />
          <v-btn v-if="sending" color="error" variant="tonal" prepend-icon="mdi-stop-circle-outline" @click="cancelCurrent">取消</v-btn>
          <v-btn v-else color="primary" variant="flat" prepend-icon="mdi-send" :disabled="!prompt.trim()" @click="send">生成报告</v-btn>
        </div>
      </v-card>
      <div class="composer-hint muted">
        {{
          autonomy === 'confirm-plan'
            ? 'Agent 会先探索数据并提交报告计划，等你确认口径后再执行生成。'
            : 'Agent 会自主完成探索、建模、核对数字与生成报告，中途不打断。'
        }}
        {{ enterprise ? '数据库只读；会话与报告保存在企业服务器（租户内隔离）。' : '数据库只读；所有文件保存在本地工作区。' }}
      </div>
    </footer>

    <v-dialog v-model="previewOpen" max-width="1120" scrollable>
      <v-card rounded="xl">
        <v-card-title class="d-flex align-center ga-2">
          <v-icon icon="mdi-web" /> {{ previewName }}
          <v-spacer />
          <v-btn variant="text" icon="mdi-close" @click="closePreview" />
        </v-card-title>
        <v-divider />
        <iframe v-if="previewUrl" :src="previewUrl" class="preview-frame" sandbox="allow-scripts" title="报告预览" />
      </v-card>
    </v-dialog>
  </div>
</template>

<script setup lang="ts">
import { computed, nextTick, onBeforeUnmount, onMounted, reactive, ref, watch } from 'vue'
import MarkdownIt from 'markdown-it'
import { api } from '../lib/api'
import { isEnterpriseMode } from '../lib/enterprise'
import type { ChatMessage, PendingToolApproval, RenderedFile, RunEvent, RunRecord, SessionRecord, SettingsView } from '../lib/types'
import { formatLabel, formatTime, isTerminalStatus, runStatusColor, runStatusLabel } from '../lib/format'
import PlanCard from '../components/PlanCard.vue'
import RunTrace from '../components/RunTrace.vue'
import OutputList from '../components/OutputList.vue'

const samples = [
  '出个 2026年1月销售分析报告',
  '帮我分析最近一个月的订单趋势',
  '出个各区域经营情况月报，含同比',
]
const formatOptions = ['html', 'docx', 'pdf', 'pptx']
const md = new MarkdownIt({ html: false, linkify: true, breaks: true })

const enterprise = isEnterpriseMode()
const settings = ref<SettingsView | null>(null)
const prompt = ref('')
const autonomy = ref<'auto' | 'confirm-plan'>('auto')
const formats = ref<string[]>(['html', 'docx'])
const sessions = ref<SessionRecord[]>([])
const sessionId = ref<string | null>(null)
const sessionPick = ref<string | null>(null)
const messages = ref<ChatMessage[]>([])
const sending = ref(false)
const errorText = ref('')
const thread = ref<HTMLElement | null>(null)
const previewOpen = ref(false)
const previewUrl = ref('')
const previewName = ref('')
const planBusyKey = ref<string | null>(null)
const planBusy = ref<'confirm' | 'revise' | ''>('')
const pendingApprovals = ref<PendingToolApproval[]>([])
const approvalsLoading = ref(false)
const approvalBusy = ref<string | null>(null)
let currentAbort: AbortController | null = null
let currentRunId: string | null = null
let approvalTimer: number | null = null
const defaultTitle = typeof document !== 'undefined' ? document.title : 'ReportStudio BI Agent'

const sessionItems = computed(() =>
  sessions.value.map((session) => ({
    title: session.title || '未命名会话',
    subtitle: formatTime(session.updatedAt),
    value: session.id,
  })),
)

function renderMarkdown(text: string) {
  return md.render(text ?? '')
}

function errorMessage(error: unknown): string {
  return error instanceof Error ? error.message : String(error)
}

async function scrollToBottom() {
  await nextTick()
  if (thread.value) thread.value.scrollTop = thread.value.scrollHeight
}

async function refreshSessions() {
  try {
    sessions.value = await api.sessions()
  } catch {
    // session list refresh is best-effort
  }
}

function applyEvent(assistant: ChatMessage, event: RunEvent) {
  const run = assistant.run
  if (!run) return
  switch (event.type) {
    case 'status':
      run.status = event.data?.status ?? run.status
      refreshApprovalTitle()
      if (run.status === 'awaiting_approval' && enterprise) void loadPendingApprovals()
      break
    case 'approval':
      run.pendingToolName = event.data?.toolName ?? run.pendingToolName
      run.pendingToolTitle = event.data?.toolTitle ?? run.pendingToolTitle
      run.pendingToolArguments = event.data?.arguments ?? run.pendingToolArguments
      run.pendingToolReason = event.data?.reason ?? run.pendingToolReason
      refreshApprovalTitle()
      if (enterprise) void loadPendingApprovals()
      break
    case 'plan':
      run.plan = event.data
      break
    case 'step':
      run.steps.push(event.data)
      break
    case 'artifact':
      run.artifacts.push(event.data)
      break
    case 'output':
      run.outputs.push(event.data)
      break
    case 'reply':
      run.reply = event.data?.reply ?? ''
      run.elapsedMs = event.data?.elapsedMs ?? run.elapsedMs
      run.truncated = Boolean(event.data?.truncated)
      run.modelCalls = event.data?.modelCalls ?? run.modelCalls
      assistant.content = run.reply
      break
    case 'error':
      run.error = event.data?.message ?? '未知错误'
      break
    case 'done':
      run.status = event.data?.status ?? run.status
      break
  }
  void scrollToBottom()
}

async function followRun(assistant: ChatMessage, manageGlobal: boolean) {
  const run = assistant.run
  if (!run || !run.id) return
  const abort = new AbortController()
  if (manageGlobal) {
    currentAbort?.abort()
    currentAbort = abort
    currentRunId = run.id
  }
  try {
    await api.streamRunEvents(run.id, (event) => applyEvent(assistant, event), abort.signal)
  } catch (error) {
    if (!abort.signal.aborted) {
      errorText.value = '事件流中断：' + errorMessage(error)
    }
  } finally {
    if (manageGlobal && currentAbort === abort) {
      currentAbort = null
      currentRunId = null
    }
    if (run.status === 'running' || run.status === 'queued') {
      try {
        const fresh = await api.run(run.id)
        Object.assign(run, fresh)
        if (run.reply) assistant.content = run.reply
      } catch {
        // keep the last known state
      }
    }
    if (manageGlobal) {
      sending.value = false
      await refreshSessions()
      sessionPick.value = sessionId.value
    }
  }
}

async function send() {
  const text = prompt.value.trim()
  if (!text || sending.value) return
  if (settings.value && !settings.value.configured) {
    errorText.value = '请先在「设置」中配置模型。'
    return
  }
  errorText.value = ''
  prompt.value = ''
  messages.value.push(reactive<ChatMessage>({ key: `u-${Date.now()}`, role: 'user', content: text }))
  const assistant = reactive<ChatMessage>({ key: `a-${Date.now()}`, role: 'assistant', content: '', runId: null, run: null })
  messages.value.push(assistant)
  sending.value = true
  planBusyKey.value = null
  await scrollToBottom()
  try {
    const started = await api.startRun({
      prompt: text,
      sessionId: sessionId.value,
      autonomy: autonomy.value,
      formats: formats.value.length > 0 ? formats.value : ['html', 'docx'],
    })
    sessionId.value = started.sessionId
    sessionPick.value = started.sessionId
    assistant.runId = started.id
    assistant.run = started
    await followRun(assistant, true)
  } catch (error) {
    errorText.value = errorMessage(error)
    sending.value = false
    const index = messages.value.indexOf(assistant)
    if (index >= 0 && !assistant.run) messages.value.splice(index, 1)
  }
}

function onKeydown(event: KeyboardEvent) {
  if (event.key === 'Enter' && !event.shiftKey && !event.isComposing) {
    event.preventDefault()
    void send()
  }
}

async function confirmPlan(run: RunRecord, approved: boolean, feedback?: string) {
  planBusyKey.value = run.id
  planBusy.value = approved ? 'confirm' : 'revise'
  try {
    await api.confirmPlan(run.id, approved, feedback ?? null)
  } catch (error) {
    errorText.value = errorMessage(error)
  } finally {
    planBusyKey.value = null
    planBusy.value = ''
  }
}

async function cancelRun(run: RunRecord) {
  try {
    await api.cancelRun(run.id)
  } catch (error) {
    errorText.value = errorMessage(error)
  }
}

/** Reminder in the window title whenever a run waits for a tool approval. */
function refreshApprovalTitle() {
  if (typeof document === 'undefined') return
  const localPending = messages.value.some((message) => message.run?.status === 'awaiting_approval')
  const count = Math.max(pendingApprovals.value.length, localPending ? 1 : 0)
  document.title = count > 0 ? `(${count}) 待审批 · ${defaultTitle}` : defaultTitle
}

async function loadPendingApprovals() {
  if (!enterprise) return
  approvalsLoading.value = true
  try {
    pendingApprovals.value = await api.pendingApprovals()
  } catch {
    // Non-managers get 403 and local setups have no queue: keep the section hidden.
    pendingApprovals.value = []
  } finally {
    approvalsLoading.value = false
    refreshApprovalTitle()
  }
}

async function decideApproval(item: PendingToolApproval, approved: boolean) {
  let feedback = ''
  if (!approved) {
    const input = window.prompt('拒绝意见（可选，会反馈给模型继续调整方案）：', '')
    if (input === null) return
    feedback = input
  }
  approvalBusy.value = item.id
  try {
    await api.approveTool(item.id, approved, feedback || null)
    await loadPendingApprovals()
    for (const message of messages.value) {
      if (!message.run || message.run.id !== item.id) continue
      try {
        Object.assign(message.run, await api.run(item.id))
      } catch {
        // keep the last known state
      }
    }
  } catch (error) {
    errorText.value = errorMessage(error)
  } finally {
    approvalBusy.value = null
  }
}

async function cancelCurrent() {
  if (!currentRunId) return
  try {
    await api.cancelRun(currentRunId)
  } catch (error) {
    errorText.value = errorMessage(error)
  }
}

function newChat() {
  currentAbort?.abort()
  currentAbort = null
  currentRunId = null
  sending.value = false
  planBusyKey.value = null
  sessionId.value = null
  sessionPick.value = null
  messages.value = []
  errorText.value = ''
}

async function onPickSession(id: string | null) {
  if (!id || sending.value) return
  await loadSession(id)
}

async function loadSession(id: string) {
  errorText.value = ''
  try {
    const session = await api.session(id)
    sessionId.value = session.id
    sessionPick.value = session.id
    const loaded: ChatMessage[] = []
    session.messages.forEach((message, index) => {
      const role: 'user' | 'assistant' = message.role === 'assistant' ? 'assistant' : 'user'
      loaded.push(reactive<ChatMessage>({
        key: `${message.runId ?? 'm'}-${index}`,
        role,
        content: message.content,
        runId: message.runId ?? null,
        run: null,
      }))
    })
    const runIds = new Set<string>()
    loaded.forEach((message) => {
      if (message.role === 'assistant' && message.runId) runIds.add(message.runId)
    })
    await Promise.all(
      Array.from(runIds).map(async (runId) => {
        try {
          const run = await api.run(runId)
          const target = loaded.find((message) => message.role === 'assistant' && message.runId === runId)
          if (target) target.run = run
        } catch {
          // a run file may be missing; the message text is still shown
        }
      }),
    )
    messages.value = loaded
    await scrollToBottom()
    // Continue following runs that are still executing / waiting for confirmation.
    for (const message of messages.value) {
      if (message.role !== 'assistant' || !message.run) continue
      if (message.run.status === 'running' || message.run.status === 'awaiting_confirmation') {
        void followRun(message, false)
      }
    }
  } catch (error) {
    errorText.value = errorMessage(error)
  }
}

function previewFromMessage(message: ChatMessage, file: RenderedFile) {
  if (message.run) void openPreview(message.run, file)
}

function confirmPlanFor(message: ChatMessage, approved: boolean) {
  if (message.run) void confirmPlan(message.run, approved)
}

function revisePlanFor(message: ChatMessage, feedback: string) {
  if (message.run) void confirmPlan(message.run, false, feedback)
}

function cancelRunFor(message: ChatMessage) {
  if (message.run) void cancelRun(message.run)
}

async function openPreview(run: RunRecord, file: RenderedFile) {
  try {
    const html = await api.runFileText(run.id, file.name)
    revokePreview()
    previewUrl.value = URL.createObjectURL(new Blob([html], { type: 'text/html;charset=utf-8' }))
    previewName.value = file.name
    previewOpen.value = true
  } catch (error) {
    errorText.value = errorMessage(error)
  }
}

function revokePreview() {
  if (previewUrl.value) {
    URL.revokeObjectURL(previewUrl.value)
    previewUrl.value = ''
  }
}

function closePreview() {
  previewOpen.value = false
}

watch(previewOpen, (open) => {
  if (!open) revokePreview()
})

onMounted(async () => {
  if (enterprise) {
    void loadPendingApprovals()
    approvalTimer = window.setInterval(() => void loadPendingApprovals(), 15000)
  }
  try {
    const [loadedSettings, sessionList] = await Promise.all([api.settings(), api.sessions()])
    settings.value = loadedSettings
    autonomy.value = loadedSettings.autonomy === 'confirm-plan' ? 'confirm-plan' : 'auto'
    formats.value = loadedSettings.formats?.length ? [...loadedSettings.formats] : ['html', 'docx']
    sessions.value = sessionList
  } catch (error) {
    errorText.value = errorMessage(error)
  }
})

onBeforeUnmount(() => {
  currentAbort?.abort()
  if (approvalTimer !== null) window.clearInterval(approvalTimer)
  if (typeof document !== 'undefined') document.title = defaultTitle
  revokePreview()
})
</script>

<style scoped>
.report-page {
  height: 100vh;
  max-width: 1160px;
  margin: 0 auto;
  padding: 20px 26px 16px;
}

.report-header {
  display: flex;
  align-items: flex-start;
  justify-content: space-between;
  gap: 16px;
  flex-wrap: wrap;
  margin-bottom: 12px;
}

.report-header > div:first-child {
  flex: 1 1 320px;
  min-width: 260px;
}

.thread {
  flex: 1;
  overflow-y: auto;
  padding: 8px 4px 16px;
}

.empty-state {
  text-align: center;
  padding: 80px 20px 40px;
  color: #334155;
}

.empty-logo {
  width: 64px;
  height: 64px;
  margin: 0 auto 14px;
  border-radius: 20px;
  background: linear-gradient(135deg, #ccfbf1, #dbeafe);
  color: #0d9488;
  display: flex;
  align-items: center;
  justify-content: center;
}

.empty-title {
  font-size: 22px;
  font-weight: 700;
}

.empty-desc {
  max-width: 520px;
  margin: 8px auto 0;
  font-size: 13px;
  color: #64748b;
  line-height: 1.7;
}

.message-row {
  margin-bottom: 16px;
}

.message-row.user {
  display: flex;
  justify-content: flex-end;
}

.user-bubble {
  max-width: 78%;
  background: #0d9488;
  color: #fff;
  padding: 10px 14px;
  border-radius: 16px 16px 4px 16px;
  font-size: 14px;
  line-height: 1.6;
  white-space: pre-wrap;
  word-break: break-word;
}

.assistant-block {
  display: flex;
  gap: 10px;
  align-items: flex-start;
}

.assistant-avatar {
  margin-top: 2px;
  width: 30px;
  height: 30px;
  border-radius: 9px;
  font-size: 12px;
}

.assistant-content {
  flex: 1;
  min-width: 0;
}

.assistant-bubble {
  background: #ffffff;
  border: 1px solid #e2e8f0;
  border-radius: 4px 16px 16px 16px;
  padding: 12px 16px;
  margin-top: 6px;
}

.thinking {
  font-size: 13px;
  padding: 6px 0;
}

.outputs-title {
  display: flex;
  align-items: center;
  gap: 6px;
  font-size: 13px;
  font-weight: 600;
  color: #0f172a;
  margin: 12px 0 6px;
}

.composer-wrap {
  padding-top: 6px;
}

.composer {
  background: #fff;
  padding: 8px 10px 8px;
}

.composer-bar {
  display: flex;
  align-items: center;
  gap: 10px;
  flex-wrap: wrap;
  margin-top: 4px;
}

.composer-hint {
  font-size: 11.5px;
  margin-top: 6px;
  padding: 0 4px;
}

.preview-frame {
  width: 100%;
  height: 74vh;
  border: 0;
  background: #fff;
}
.pending-card {
  background: #fffbeb;
}
.pending-row {
  display: flex;
  justify-content: space-between;
  align-items: flex-start;
  gap: 12px;
  padding: 8px 0;
  border-top: 1px solid #e2e8f0;
}
.pending-row:first-child {
  border-top: none;
}
.pending-info {
  min-width: 0;
  flex: 1;
}
.pending-args {
  white-space: normal;
  word-break: break-all;
  max-height: 80px;
  overflow: auto;
}
</style>
