<template>
  <div class="page settings-page">
    <div class="page-header">
      <div>
        <h1 class="page-title">设置</h1>
        <div class="page-desc">
          {{
            enterpriseMode
              ? '配置个人运行偏好；对话模型与向量模型由企业管理员在服务端配置。'
              : '配置对话模型与向量模型（任意 OpenAI 兼容服务）；配置保存在本地工作区，API Key 只写不读。'
          }}
        </div>
      </div>
    </div>

    <v-alert v-if="errorText" type="error" variant="tonal" density="compact" class="mb-3 closable" @click:close="errorText = ''">{{ errorText }}</v-alert>
    <v-alert v-if="notice" type="success" variant="tonal" density="compact" class="mb-3 closable" @click:close="notice = ''">{{ notice }}</v-alert>

    <v-alert v-if="enterpriseMode" type="info" variant="tonal" density="compact" border="start" class="mb-4">
      企业模式：对话模型、Embedding 模型和 API Key 由租户管理员在服务端管理，这里只保留个人运行偏好。保存后仅提交偏好字段。
    </v-alert>

    <template v-if="!enterpriseMode">
    <v-card variant="flat" border class="mb-4">
      <v-card-title class="d-flex align-center ga-2 text-subtitle-2">
        <v-icon icon="mdi-robot-outline" /> 对话模型
        <v-chip size="x-small" variant="tonal" :color="settings?.configured ? 'success' : 'warning'">{{ settings?.configured ? '已配置' : '未配置' }}</v-chip>
      </v-card-title>
      <v-divider />
      <v-card-text class="pt-4 d-flex flex-column ga-3">
        <v-alert type="info" variant="tonal" density="compact">
          选择模型服务商后会自动填入 Base URL 和推荐模型，只需填写 API Key 即可。模型需要支持 Chat Completions 的 tool calling（函数调用）；列表里没有的服务（Azure OpenAI、企业自建网关等）请选择「自定义」手动填写。
        </v-alert>
        <div class="two-col">
          <v-select
            v-model="selectedChatProvider"
            :items="chatProviderItems"
            label="模型服务商"
            hint="选择预设自动填写地址与模型；选「自定义」可接入任意 OpenAI 兼容服务"
            persistent-hint
            @update:model-value="onChatProviderChange"
          />
          <v-text-field
            v-model="form.apiKey"
            label="API Key"
            type="password"
            autocomplete="off"
            :placeholder="apiKeyPlaceholder"
          />
        </div>
        <v-alert v-if="selectedChatProviderPreset?.note" type="info" variant="tonal" density="compact" class="text-caption">
          {{ selectedChatProviderPreset.note }}
        </v-alert>
        <div class="two-col">
          <v-text-field
            v-model="form.baseUrl"
            label="Base URL *"
            placeholder="https://api.openai.com/v1"
            hint="通常以 /v1 结尾；也可以填完整的 /chat/completions 地址"
            persistent-hint
            @update:model-value="onChatBaseUrlInput"
          />
          <v-combobox
            v-model="form.model"
            :items="chatModelItems"
            label="模型名称 *"
            placeholder="从推荐中选择，或输入服务商控制台的模型 ID"
            hint="可自由输入；必须支持函数调用"
            persistent-hint
            hide-no-data
          />
        </div>
        <div class="d-flex align-center ga-3 flex-wrap">
          <v-btn variant="tonal" prepend-icon="mdi-connection" :loading="testingModel" @click="testModel">测试对话模型</v-btn>
          <span v-if="modelTestText" class="text-caption" :class="modelTestOk ? 'text-success' : 'text-error'">{{ modelTestText }}</span>
        </div>
      </v-card-text>
    </v-card>

    <v-card variant="flat" border class="mb-4">
      <v-card-title class="d-flex align-center ga-2 text-subtitle-2">
        <v-icon icon="mdi-vector-square" /> 向量模型（Embedding，用于知识库语义检索）
        <v-chip size="x-small" variant="tonal" :color="settings?.embeddingConfigured ? 'success' : 'warning'">{{ settings?.embeddingConfigured ? '已配置' : '未配置（仅关键词检索）' }}</v-chip>
      </v-card-title>
      <v-divider />
      <v-card-text class="pt-4 d-flex flex-column ga-3">
        <v-alert type="info" variant="tonal" density="compact">
          调用任意 OpenAI 兼容的 <span class="mono">/embeddings</span> 接口。可下拉选择 Embedding 服务商，或选择「留空：复用对话模型配置」（例如同一服务的 <span class="mono">text-embedding-3-small</span>，或 Ollama 的 <span class="mono">qwen3-embedding:0.6b</span> / <span class="mono">bge-m3</span>）。更换模型后需要重建知识库索引。
        </v-alert>
        <div class="two-col">
          <v-select
            v-model="selectedEmbeddingProvider"
            :items="embeddingProviderItems"
            label="Embedding 服务商"
            hint="选择预设自动填入地址与推荐模型；也可留空复用对话模型"
            persistent-hint
            @update:model-value="onEmbeddingProviderChange"
          />
          <v-combobox
            v-model="form.embeddingModel"
            :items="embeddingModelItems"
            label="Embedding 模型"
            placeholder="例如 text-embedding-3-small / qwen3-embedding:0.6b / bge-m3"
            hint="可自由输入；不配置则知识库仅关键词检索"
            persistent-hint
            hide-no-data
          />
        </div>
        <v-alert v-if="selectedEmbeddingProviderPreset?.note" type="info" variant="tonal" density="compact" class="text-caption">
          {{ selectedEmbeddingProviderPreset.note }}
        </v-alert>
        <div class="two-col">
          <v-text-field
            v-model="form.embeddingBaseUrl"
            label="Embedding Base URL（可选）"
            placeholder="留空则复用对话模型 Base URL"
            hint="留空时与对话模型共用 Base URL；API Key 留空也共用对话模型的 Key"
            persistent-hint
            @update:model-value="onEmbeddingBaseUrlInput"
          />
          <v-text-field
            v-model="form.embeddingApiKey"
            label="Embedding API Key（可选）"
            type="password"
            autocomplete="off"
            :placeholder="settings?.embeddingApiKeyConfigured ? '已配置（留空保持不变）' : '留空则复用对话模型 API Key'"
          />
        </div>
        <div class="d-flex align-center ga-3 flex-wrap">
          <v-btn variant="tonal" prepend-icon="mdi-connection" :loading="testingEmbedding" @click="testEmbedding">测试 Embedding</v-btn>
          <span v-if="embeddingTestText" class="text-caption" :class="embeddingTestOk ? 'text-success' : 'text-error'">{{ embeddingTestText }}</span>
        </div>
      </v-card-text>
    </v-card>
    </template>

    <v-card variant="flat" border class="mb-4">
      <v-card-title class="d-flex align-center ga-2 text-subtitle-2"><v-icon icon="mdi-tune-variant" /> 运行偏好</v-card-title>
      <v-divider />
      <v-card-text class="pt-4 d-flex flex-column ga-3">
        <div class="two-col">
          <v-select v-model="form.autonomy" :items="autonomyItems" label="默认自动化程度" hint="可在每次发起任务时临时切换" persistent-hint />
          <v-select v-model="form.formats" :items="formatItems" label="默认输出格式" multiple chips />
        </div>
        <div class="three-col">
          <v-text-field v-model.number="form.maxSteps" label="最大工具轮数" type="number" hint="1-60，默认 28" persistent-hint />
          <v-text-field v-model.number="form.temperature" label="采样温度" type="number" step="0.1" hint="0-2，默认 0.1" persistent-hint />
          <v-text-field v-model.number="form.timeoutSeconds" label="模型调用超时（秒）" type="number" hint="10-600，默认 180" persistent-hint />
        </div>
        <v-textarea v-model="form.instructions" label="额外工作区指令（可选）" rows="2" auto-grow placeholder="例如：金额单位统一为万元；报告需包含风险提示章节；默认按自然月出报告。" />
      </v-card-text>
      <v-card-actions class="px-4 pb-4">
        <v-btn color="primary" variant="flat" prepend-icon="mdi-content-save-outline" :loading="saving" @click="save">保存设置</v-btn>
        <v-spacer />
        <v-btn variant="text" :disabled="saving" @click="load">放弃修改</v-btn>
      </v-card-actions>
    </v-card>

    <v-card v-if="!enterpriseMode" variant="flat" border class="mb-4">
      <v-card-title class="d-flex align-center ga-2 text-subtitle-2"><v-icon icon="mdi-folder-cog-outline" /> 工作区</v-card-title>
      <v-divider />
      <v-card-text class="pt-3 text-body-2">
        <div class="kv-row"><span class="muted">工作区目录</span><span class="mono">{{ currentWorkspace || '—' }}</span></div>
        <div class="kv-row"><span class="muted">配置文件</span><span class="mono">{{ currentWorkspace ? currentWorkspace + '\\biagent.json' : '—' }}</span></div>
        <div class="kv-row"><span class="muted">目录结构</span><span class="mono">data/（定义与模板） · knowledge/（知识库） · output/（报告） · state/（运行记录与索引）</span></div>
        <div class="mt-2 muted text-caption">
          数据库连接串与 API Key 都保存在本机工作区中，不会发送给模型。环境变量 BIAGENT_MODEL、BIAGENT_API_KEY、BIAGENT_EMBEDDING_MODEL 等会覆盖这里的配置。
        </div>
        <v-alert v-if="workspaceError" type="error" variant="tonal" density="compact" class="mt-3">{{ workspaceError }}</v-alert>
        <v-alert v-if="workspaceInfo?.envOverride" type="info" variant="tonal" density="compact" class="mt-3">
          当前工作区由环境变量 <span class="mono">BIAGENT_WORKSPACE</span> 指定为
          <span class="mono">{{ workspaceInfo.envOverride }}</span>，界面中的目录设置暂不生效；移除该环境变量后可使用下方设置。
        </v-alert>
        <template v-if="isTauri">
          <div class="workspace-edit mt-3">
            <v-text-field
              v-model="workspaceDraft"
              label="工作区目录"
              placeholder="例如 D:\bi-workspace"
              density="compact"
              hide-details
              :disabled="workspaceBusy || !!workspaceInfo?.envOverride"
            />
            <v-btn
              variant="tonal"
              prepend-icon="mdi-folder-open-outline"
              :loading="workspacePicking"
              :disabled="workspaceBusy || !!workspaceInfo?.envOverride"
              @click="pickWorkspace"
            >
              选择目录…
            </v-btn>
            <v-btn
              color="primary"
              variant="flat"
              prepend-icon="mdi-check"
              :loading="workspaceApplying"
              :disabled="!canApplyWorkspace"
              @click="applyWorkspace"
            >
              应用
            </v-btn>
            <v-btn
              variant="text"
              :disabled="workspaceBusy || !!workspaceInfo?.envOverride || !workspaceInfo?.configuredPath"
              @click="resetWorkspace"
            >
              恢复默认
            </v-btn>
          </div>
          <div class="mt-2 muted text-caption">
            应用后会重启本地服务并重新加载应用；不同工作区的数据源、知识库、报告与会话相互独立，当前运行中的任务会中断。可直接输入一个尚不存在的目录，应用时会自动创建；默认目录为
            <span class="mono">{{ workspaceInfo?.defaultPath || '—' }}</span>。
          </div>
        </template>
        <div v-else class="mt-2 muted text-caption">
          工作区目录设置仅在桌面应用中可用；浏览器开发模式可通过后端参数 <span class="mono">--dir</span> 指定。
        </div>
      </v-card-text>
    </v-card>

    <v-card variant="flat" border>
      <v-card-title class="d-flex align-center ga-2 text-subtitle-2">
        <v-icon icon="mdi-monitor-edit-outline" /> 运行模式
        <v-chip size="x-small" variant="tonal" :color="enterpriseMode ? 'primary' : 'success'">{{ enterpriseMode ? '企业服务器' : '本地工作区' }}</v-chip>
      </v-card-title>
      <v-divider />
      <v-card-text class="pt-4 d-flex flex-column ga-3">
        <v-alert v-if="modeError" type="error" variant="tonal" density="compact">{{ modeError }}</v-alert>
        <template v-if="isTauri">
          <template v-if="enterpriseMode">
            <div class="text-body-2">
              当前连接企业服务器 <span class="mono">{{ enterpriseState.serverUrl }}</span>。企业模式不会启动本地后端，也不会读写本地工作区；会话、知识库与报告保存在企业服务端。
            </div>
            <div class="d-flex align-center ga-2 flex-wrap">
              <v-btn variant="tonal" color="error" prepend-icon="mdi-logout" :loading="modeSwitching" @click="logoutAndReload">退出登录</v-btn>
              <v-btn variant="tonal" prepend-icon="mdi-laptop" :loading="modeSwitching" @click="switchToLocal">切换回本地工作区</v-btn>
            </div>
          </template>
          <template v-else>
            <div class="text-body-2 muted">
              切换到企业模式后，桌面端不再启动本地 sidecar，而是连接企业服务器并在系统浏览器中完成企业账号登录；本地工作区数据保持不变。
            </div>
            <div class="two-col">
              <v-text-field
                v-model="enterpriseUrl"
                label="企业服务器地址"
                placeholder="https://bi.example.com"
                hint="必须使用 https://；仅本机调试允许 http://localhost 或 http://127.0.0.1"
                persistent-hint
              />
            </div>
            <div>
              <v-btn color="primary" variant="flat" prepend-icon="mdi-office-building-outline" :loading="modeSwitching" @click="switchToEnterprise">
                保存并切换到企业模式
              </v-btn>
            </div>
          </template>
        </template>
        <div v-else class="text-body-2 muted">
          浏览器开发模式固定使用本地后端（VITE_BIAGENT_URL）；本地工作区 / 企业服务器的切换仅在桌面应用中可用。
        </div>
      </v-card-text>
    </v-card>
  </div>
</template>

<script setup lang="ts">
import { computed, onMounted, reactive, ref } from 'vue'
import { api, isTauri } from '../lib/api'
import {
  enterpriseState,
  errorMessage,
  logoutEnterprise,
  normalizeServerUrl,
  switchAppMode,
} from '../lib/enterprise'
import {
  CUSTOM_PROVIDER_ID,
  REUSE_PROVIDER_ID,
  chatProviders,
  embeddingProviders,
  findChatProvider,
  findEmbeddingProvider,
  normalizeBaseUrl,
  resolveChatSelection,
  resolveEmbeddingSelection,
} from '../lib/providers'
import type { SettingsUpdate, SettingsView, WorkspaceInfo } from '../lib/types'

const autonomyItems = [
  { title: '全自动：不打断，直接执行到出报告', value: 'auto' },
  { title: '计划确认：先提交报告计划，确认后再执行', value: 'confirm-plan' },
]
const formatItems = [
  { title: 'HTML（看板式可视化报告）', value: 'html' },
  { title: 'DOCX（叙述式 Word 报告）', value: 'docx' },
  { title: 'PDF（需要本机有转换器）', value: 'pdf' },
  { title: 'PPTX（需要 PPTX 模板）', value: 'pptx' },
]

const chatProviderItems = [
  ...chatProviders.map((provider) => ({ title: `${provider.name}（${provider.region}）`, value: provider.id })),
  { title: '自定义（手动填写）', value: CUSTOM_PROVIDER_ID },
]

const embeddingProviderItems = [
  { title: '留空：复用对话模型配置', value: REUSE_PROVIDER_ID },
  ...embeddingProviders.map((provider) => ({ title: `${provider.name}（${provider.region}）`, value: provider.id })),
  { title: '自定义（手动填写）', value: CUSTOM_PROVIDER_ID },
]

const settings = ref<SettingsView | null>(null)
const errorText = ref('')
const notice = ref('')
const saving = ref(false)
const enterpriseMode = computed(() => enterpriseState.mode === 'enterprise')
const modeSwitching = ref(false)
const modeError = ref('')
const enterpriseUrl = ref((typeof localStorage !== 'undefined' && localStorage.getItem('biagent.enterpriseUrl')) || '')
const testingModel = ref(false)
const testingEmbedding = ref(false)
const modelTestText = ref('')
const modelTestOk = ref(false)
const embeddingTestText = ref('')
const embeddingTestOk = ref(false)
const selectedChatProvider = ref(CUSTOM_PROVIDER_ID)
const selectedEmbeddingProvider = ref(REUSE_PROVIDER_ID)
const workspaceInfo = ref<WorkspaceInfo | null>(null)
const workspaceDraft = ref('')
const workspaceError = ref('')
const workspacePicking = ref(false)
const workspaceApplying = ref(false)
const workspaceBusy = computed(() => workspacePicking.value || workspaceApplying.value)
const currentWorkspace = computed(() => workspaceInfo.value?.path || settings.value?.workspace || '')
const canApplyWorkspace = computed(() => {
  const target = workspaceDraft.value.trim()
  return (
    !workspaceBusy.value &&
    !workspaceInfo.value?.envOverride &&
    target.length > 0 &&
    target !== currentWorkspace.value
  )
})

const selectedChatProviderPreset = computed(() => findChatProvider(selectedChatProvider.value))
const selectedEmbeddingProviderPreset = computed(() => findEmbeddingProvider(selectedEmbeddingProvider.value))
const chatModelItems = computed(() => selectedChatProviderPreset.value?.models ?? [])
const embeddingModelItems = computed(() => selectedEmbeddingProviderPreset.value?.models ?? [])
const apiKeyPlaceholder = computed(() => {
  if (settings.value?.apiKeyConfigured) return '已配置（留空保持不变，输入新值可替换）'
  const preset = selectedChatProviderPreset.value
  if (!preset) return '请输入 API Key；仅保存在本机工作区的 biagent.json'
  return preset.keyOptional
    ? `${preset.name}可留空或填任意值；仅保存在本机工作区的 biagent.json`
    : `请输入 ${preset.name} 的 API Key；仅保存在本机工作区的 biagent.json`
})

const form = reactive({
  baseUrl: '',
  model: '',
  apiKey: '',
  embeddingModel: '',
  embeddingBaseUrl: '',
  embeddingApiKey: '',
  autonomy: 'auto',
  formats: ['html', 'docx'] as string[],
  maxSteps: 28,
  temperature: 0.1,
  timeoutSeconds: 180,
  instructions: '',
})

function applySettings(loaded: SettingsView) {
  settings.value = loaded
  form.baseUrl = loaded.baseUrl
  form.model = loaded.model
  form.apiKey = ''
  form.embeddingModel = loaded.embeddingModel
  form.embeddingBaseUrl = loaded.embeddingBaseUrl
  form.embeddingApiKey = ''
  selectedChatProvider.value = resolveChatSelection(loaded.baseUrl)
  selectedEmbeddingProvider.value = resolveEmbeddingSelection(loaded.embeddingBaseUrl)
  form.autonomy = loaded.autonomy === 'confirm-plan' ? 'confirm-plan' : 'auto'
  form.formats = loaded.formats?.length ? [...loaded.formats] : ['html', 'docx']
  form.maxSteps = loaded.maxSteps
  form.temperature = loaded.temperature
  form.timeoutSeconds = loaded.timeoutSeconds
  form.instructions = loaded.instructions
}

function onChatProviderChange(value: string | null) {
  selectedChatProvider.value = value ?? CUSTOM_PROVIDER_ID
  const preset = findChatProvider(selectedChatProvider.value)
  if (!preset) return
  form.baseUrl = preset.baseUrl
  form.model = preset.defaultModel
}

function onChatBaseUrlInput(value: string) {
  if (selectedChatProvider.value === CUSTOM_PROVIDER_ID) return
  const preset = findChatProvider(selectedChatProvider.value)
  if (preset && normalizeBaseUrl(value) !== normalizeBaseUrl(preset.baseUrl)) {
    selectedChatProvider.value = CUSTOM_PROVIDER_ID
  }
}

function onEmbeddingProviderChange(value: string | null) {
  selectedEmbeddingProvider.value = value ?? REUSE_PROVIDER_ID
  if (selectedEmbeddingProvider.value === REUSE_PROVIDER_ID) {
    form.embeddingBaseUrl = ''
    return
  }
  const preset = findEmbeddingProvider(selectedEmbeddingProvider.value)
  if (!preset) return
  form.embeddingBaseUrl = preset.baseUrl
  form.embeddingModel = preset.defaultModel
}

function onEmbeddingBaseUrlInput(value: string) {
  if (selectedEmbeddingProvider.value === CUSTOM_PROVIDER_ID) return
  const preset = findEmbeddingProvider(selectedEmbeddingProvider.value)
  if (!preset) {
    // Reuse mode: typing a URL leaves reuse; match a preset when possible.
    if (normalizeBaseUrl(value)) selectedEmbeddingProvider.value = resolveEmbeddingSelection(value)
    return
  }
  if (normalizeBaseUrl(value) !== normalizeBaseUrl(preset.baseUrl)) {
    selectedEmbeddingProvider.value = resolveEmbeddingSelection(value)
  }
}

async function load() {
  errorText.value = ''
  try {
    applySettings(await api.settings())
  } catch (error) {
    errorText.value = error instanceof Error ? error.message : String(error)
  }
}

async function loadWorkspace() {
  if (!isTauri || enterpriseMode.value) return
  workspaceError.value = ''
  try {
    const info = await api.workspaceInfo()
    workspaceInfo.value = info
    workspaceDraft.value = info.path
  } catch (error) {
    workspaceError.value = errorMessage(error)
  }
}

async function pickWorkspace() {
  workspaceError.value = ''
  workspacePicking.value = true
  try {
    const selected = await api.pickWorkspaceDirectory(workspaceDraft.value.trim() || currentWorkspace.value)
    if (selected) workspaceDraft.value = selected
  } catch (error) {
    workspaceError.value = errorMessage(error)
  } finally {
    workspacePicking.value = false
  }
}

async function applyWorkspace() {
  const target = workspaceDraft.value.trim()
  if (!target) return
  if (
    !window.confirm(
      `将本地工作区设置为：\n${target}\n\n本地服务会重启并重新加载应用，当前运行中的任务会中断；不同工作区的数据源、知识库、报告与会话相互独立。继续吗？`,
    )
  ) {
    return
  }
  workspaceApplying.value = true
  workspaceError.value = ''
  try {
    await api.setWorkspaceDirectory(target)
    window.location.reload()
  } catch (error) {
    workspaceError.value = errorMessage(error)
  } finally {
    workspaceApplying.value = false
  }
}

async function resetWorkspace() {
  const target = workspaceInfo.value?.defaultPath || '默认目录'
  if (
    !window.confirm(
      `恢复默认工作区目录？\n${target}\n\n本地服务会重启并重新加载应用，当前运行中的任务会中断。继续吗？`,
    )
  ) {
    return
  }
  workspaceApplying.value = true
  workspaceError.value = ''
  try {
    await api.setWorkspaceDirectory('')
    window.location.reload()
  } catch (error) {
    workspaceError.value = errorMessage(error)
  } finally {
    workspaceApplying.value = false
  }
}

async function save() {
  saving.value = true
  errorText.value = ''
  notice.value = ''
  try {
    // Enterprise mode only submits personal preferences: model / base URL / keys are tenant-managed.
    const preferences: SettingsUpdate = {
      autonomy: form.autonomy,
      formats: form.formats,
      maxSteps: Number(form.maxSteps),
      temperature: Number(form.temperature),
      timeoutSeconds: Number(form.timeoutSeconds),
      instructions: form.instructions,
    }
    const update: SettingsUpdate = enterpriseMode.value
      ? preferences
      : {
          ...preferences,
          baseUrl: form.baseUrl.trim(),
          model: form.model.trim(),
          embeddingModel: form.embeddingModel.trim(),
          embeddingBaseUrl: form.embeddingBaseUrl.trim(),
        }
    if (!enterpriseMode.value) {
      if (form.apiKey.trim()) update.apiKey = form.apiKey.trim()
      if (form.embeddingApiKey.trim()) update.embeddingApiKey = form.embeddingApiKey.trim()
    }
    const saved = await api.updateSettings(update)
    applySettings(saved)
    notice.value = '设置已保存'
  } catch (error) {
    errorText.value = error instanceof Error ? error.message : String(error)
  } finally {
    saving.value = false
  }
}

async function testModel() {
  testingModel.value = true
  modelTestText.value = ''
  try {
    const result = await api.testModel()
    modelTestOk.value = result.ok
    modelTestText.value = result.ok ? `连接成功：${result.model ?? ''} 返回「${(result.reply ?? '').slice(0, 60)}」` : `失败：${result.error ?? '未知错误'}`
  } catch (error) {
    modelTestOk.value = false
    modelTestText.value = error instanceof Error ? error.message : String(error)
  } finally {
    testingModel.value = false
  }
}

async function testEmbedding() {
  testingEmbedding.value = true
  embeddingTestText.value = ''
  try {
    const result = await api.testEmbedding()
    embeddingTestOk.value = result.ok
    embeddingTestText.value = result.ok
      ? `连接成功：${result.model ?? ''}（${result.dimensions ?? 0} 维向量）`
      : `失败：${result.error ?? '未知错误'}`
  } catch (error) {
    embeddingTestOk.value = false
    embeddingTestText.value = error instanceof Error ? error.message : String(error)
  } finally {
    testingEmbedding.value = false
  }
}

async function switchToEnterprise() {
  modeError.value = ''
  let url = ''
  try {
    url = normalizeServerUrl(enterpriseUrl.value)
  } catch (error) {
    modeError.value = errorMessage(error)
    return
  }
  if (!window.confirm(`切换到企业服务器 ${url}？\n应用将重新加载并打开系统浏览器登录。本地工作区数据保持不变。`)) return
  modeSwitching.value = true
  try {
    await switchAppMode('enterprise', url)
    localStorage.setItem('biagent.enterpriseUrl', url)
    window.location.reload()
  } catch (error) {
    modeError.value = errorMessage(error)
  } finally {
    modeSwitching.value = false
  }
}

async function switchToLocal() {
  if (!window.confirm('切换回本地工作区？将清除当前企业服务器的登录凭据，本地工作区数据不受影响。')) return
  modeSwitching.value = true
  modeError.value = ''
  try {
    await switchAppMode('local')
    window.location.reload()
  } catch (error) {
    modeError.value = errorMessage(error)
  } finally {
    modeSwitching.value = false
  }
}

async function logoutAndReload() {
  if (!window.confirm('退出企业服务器登录？')) return
  modeSwitching.value = true
  modeError.value = ''
  try {
    await logoutEnterprise()
    window.location.reload()
  } catch (error) {
    modeError.value = errorMessage(error)
  } finally {
    modeSwitching.value = false
  }
}

onMounted(() => {
  void load()
  void loadWorkspace()
})
</script>

<style scoped>
.settings-page {
  max-width: 1000px;
}

.two-col {
  display: grid;
  grid-template-columns: repeat(auto-fit, minmax(280px, 1fr));
  gap: 16px;
}

.workspace-edit {
  display: grid;
  grid-template-columns: minmax(0, 1fr) auto auto auto;
  gap: 8px;
  align-items: center;
}

@media (max-width: 760px) {
  .workspace-edit {
    grid-template-columns: 1fr;
  }
}

.three-col {
  display: grid;
  grid-template-columns: repeat(auto-fit, minmax(200px, 1fr));
  gap: 16px;
}

.kv-row {
  display: flex;
  gap: 16px;
  padding: 4px 0;
  flex-wrap: wrap;
}

.kv-row .muted {
  width: 96px;
  flex-shrink: 0;
}
</style>
