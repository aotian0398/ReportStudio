/**
 * Built-in OpenAI-compatible provider presets for the settings page.
 * Selecting a preset fills the Base URL and a recommended model so the user only has to paste an API key.
 * Model names are editable (v-combobox); URLs may change over time, check the provider console when in doubt.
 */

export type ProviderRegion = '国内' | '国外' | '本地'

export interface ChatProviderPreset {
  id: string
  name: string
  region: ProviderRegion
  baseUrl: string
  defaultModel: string
  models: string[]
  /** No real API key required (local / self-hosted). */
  keyOptional?: boolean
  note?: string
}

export interface EmbeddingProviderPreset {
  id: string
  name: string
  region: ProviderRegion
  baseUrl: string
  defaultModel: string
  models: string[]
  keyOptional?: boolean
  note?: string
}

export const CUSTOM_PROVIDER_ID = 'custom'
export const REUSE_PROVIDER_ID = 'reuse'

export const chatProviders: ChatProviderPreset[] = [
  // ---------------------------------------------------------------- 国内
  {
    id: 'deepseek',
    name: 'DeepSeek 深度求索',
    region: '国内',
    baseUrl: 'https://api.deepseek.com/v1',
    defaultModel: 'deepseek-v4-pro',
    models: ['deepseek-v4-pro', 'deepseek-flash'],
    note: '旧版 deepseek-chat / deepseek-reasoner 已停用；如账号仍在使用旧模型名，可直接在模型框中修改。',
  },
  {
    id: 'qwen',
    name: '阿里云百炼（通义千问）',
    region: '国内',
    baseUrl: 'https://dashscope.aliyuncs.com/compatible-mode/v1',
    defaultModel: 'qwen-plus',
    models: ['qwen-plus', 'qwen-max', 'qwen-turbo', 'qwen3.7-plus'],
    note: '中国内地账号使用上面的地址；国际站（新加坡）请把域名换成 dashscope-intl.aliyuncs.com。',
  },
  {
    id: 'glm',
    name: '智谱 GLM（BigModel）',
    region: '国内',
    baseUrl: 'https://open.bigmodel.cn/api/paas/v4',
    defaultModel: 'glm-5.3',
    models: ['glm-5.3', 'glm-5.3-flash', 'glm-5'],
    note: '智谱的 OpenAI 兼容路径是 /api/paas/v4（不是 /v1）；国际站为 https://api.z.ai/api/paas/v4。',
  },
  {
    id: 'kimi',
    name: '月之暗面 Kimi（Moonshot）',
    region: '国内',
    baseUrl: 'https://api.moonshot.cn/v1',
    defaultModel: 'kimi-k3',
    models: ['kimi-k3', 'kimi-k2.6', 'moonshot-v1-128k'],
    note: '国内账号使用 api.moonshot.cn；国际站请把域名换成 api.moonshot.ai。',
  },
  {
    id: 'siliconflow',
    name: '硅基流动 SiliconFlow',
    region: '国内',
    baseUrl: 'https://api.siliconflow.cn/v1',
    defaultModel: 'deepseek-ai/DeepSeek-V4.1-Flash',
    models: ['deepseek-ai/DeepSeek-V4.1-Flash', 'deepseek-ai/DeepSeek-V4', 'Qwen/Qwen3-32B-Instruct'],
    note: '聚合平台，模型名使用「组织/模型」格式，可在硅基流动控制台复制完整模型 ID。',
  },
  {
    id: 'volcengine',
    name: '火山方舟（豆包）',
    region: '国内',
    baseUrl: 'https://ark.cn-beijing.volces.com/api/v3',
    defaultModel: 'doubao-seed-2-2-turbo-261215',
    models: ['doubao-seed-2-2-turbo-261215', 'doubao-seed-evolving'],
    note: '模型名可填火山方舟控制台的模型 ID，也可以填自建推理接入点 ID（ep-xxxx）。',
  },
  {
    id: 'hunyuan',
    name: '腾讯混元',
    region: '国内',
    baseUrl: 'https://api.hunyuan.cloud.tencent.com/v1',
    defaultModel: 'hunyuan-turbos-latest',
    models: ['hunyuan-turbos-latest', 'hunyuan-t1-latest'],
  },
  {
    id: 'qianfan',
    name: '百度千帆（文心 ERNIE）',
    region: '国内',
    baseUrl: 'https://qianfan.baidubce.com/v2',
    defaultModel: 'ernie-5.1',
    models: ['ernie-5.1', 'ernie-5.5-flash-preview', 'deepseek-v4.1-flash'],
    note: '需使用千帆新版 /v2 端点对应的 API Key（旧版 Access Key / Secret Key 不通用）。',
  },
  {
    id: 'minimax',
    name: 'MiniMax（稀宇科技）',
    region: '国内',
    baseUrl: 'https://api.minimaxi.com/v1',
    defaultModel: 'MiniMax-M3.1-Flash',
    models: ['MiniMax-M3.1-Flash', 'MiniMax-M3'],
  },
  // ---------------------------------------------------------------- 国外
  {
    id: 'openai',
    name: 'OpenAI',
    region: '国外',
    baseUrl: 'https://api.openai.com/v1',
    defaultModel: 'gpt-5.2',
    models: ['gpt-5.2', 'gpt-5.4', 'gpt-6.2-sol', 'gpt-6.3-astra'],
    note: '本应用通过 /chat/completions 调用并依赖工具调用（tool calling）；如所选 GPT-6 模型只支持 Responses API 的工具调用，请改用 gpt-5.2 等支持 Chat Completions 工具调用的模型。Azure OpenAI 请选择「自定义」并填写自己的资源地址。',
  },
  {
    id: 'anthropic',
    name: 'Anthropic Claude（OpenAI 兼容层）',
    region: '国外',
    baseUrl: 'https://api.anthropic.com/v1',
    defaultModel: 'claude-opus-5-6',
    models: ['claude-opus-5-6', 'claude-sonnet-5-5', 'claude-opus-5-5'],
    note: 'Anthropic 的 OpenAI 兼容层主要用于测试对比，部分 OpenAI 参数会被忽略；Claude 4.7 及以上模型要求 temperature=1，如遇 400 报错请到「运行偏好」把采样温度改为 1。',
  },
  {
    id: 'gemini',
    name: 'Google Gemini',
    region: '国外',
    baseUrl: 'https://generativelanguage.googleapis.com/v1beta/openai/',
    defaultModel: 'gemini-3.8-flash',
    models: ['gemini-3.8-flash', 'gemini-3-flash', 'gemini-2.5-pro'],
    note: '使用 Google AI Studio 的 Gemini API Key；OpenAI 兼容层目前为 beta。',
  },
  {
    id: 'openrouter',
    name: 'OpenRouter（模型聚合）',
    region: '国外',
    baseUrl: 'https://openrouter.ai/api/v1',
    defaultModel: 'anthropic/claude-sonnet-5.6',
    models: ['anthropic/claude-sonnet-5.6', 'openai/gpt-6.2-sol', 'google/gemini-3.8-flash'],
    note: '一个 Key 调用多家模型，模型名使用「厂商/模型」格式（如 anthropic/claude-sonnet-5.6）。',
  },
  {
    id: 'mistral',
    name: 'Mistral AI',
    region: '国外',
    baseUrl: 'https://api.mistral.ai/v1',
    defaultModel: 'mistral-large-latest',
    models: ['mistral-large-latest', 'mistral-medium-latest', 'mistral-small-latest'],
  },
  {
    id: 'xai',
    name: 'xAI Grok',
    region: '国外',
    baseUrl: 'https://api.x.ai/v1',
    defaultModel: 'grok-4',
    models: ['grok-4', 'grok-4-fast'],
    note: '模型名以 xAI 控制台为准，可直接在模型框中输入。',
  },
  {
    id: 'groq',
    name: 'Groq',
    region: '国外',
    baseUrl: 'https://api.groq.com/openai/v1',
    defaultModel: 'llama-3.3-70b-versatile',
    models: ['llama-3.3-70b-versatile', 'openai/gpt-oss-120b', 'openai/gpt-oss-20b'],
    note: 'Groq 的兼容路径是 /openai/v1。',
  },
  // ---------------------------------------------------------------- 本地 / 自建
  {
    id: 'ollama',
    name: 'Ollama（本地）',
    region: '本地',
    baseUrl: 'http://127.0.0.1:11434/v1',
    defaultModel: 'qwen3:8b',
    models: ['qwen3:8b', 'qwen3:14b', 'llama3.1:8b'],
    keyOptional: true,
    note: '本地模型无需真实 Key，API Key 可留空或填任意占位符（如 ollama）；模型名需与 `ollama list` 中的名称一致。',
  },
  {
    id: 'lmstudio',
    name: 'LM Studio（本地）',
    region: '本地',
    baseUrl: 'http://127.0.0.1:1234/v1',
    defaultModel: 'local-model',
    models: ['local-model'],
    keyOptional: true,
    note: '模型名填 LM Studio 中已加载模型的标识（可在 LM Studio 的 Local Server 页面查看）。',
  },
  {
    id: 'vllm',
    name: 'vLLM（自建）',
    region: '本地',
    baseUrl: 'http://127.0.0.1:8000/v1',
    defaultModel: 'Qwen/Qwen3-32B-Instruct',
    models: ['Qwen/Qwen3-32B-Instruct'],
    keyOptional: true,
    note: 'vLLM 未配置 --api-key 时 API Key 可留空或填 EMPTY；需使用支持工具调用（--enable-auto-tool-choice）的模型与启动参数。',
  },
]

export const embeddingProviders: EmbeddingProviderPreset[] = [
  {
    id: 'openai',
    name: 'OpenAI',
    region: '国外',
    baseUrl: 'https://api.openai.com/v1',
    defaultModel: 'text-embedding-3-small',
    models: ['text-embedding-3-small', 'text-embedding-3-large'],
  },
  {
    id: 'gemini',
    name: 'Google Gemini',
    region: '国外',
    baseUrl: 'https://generativelanguage.googleapis.com/v1beta/openai/',
    defaultModel: 'gemini-embedding-001',
    models: ['gemini-embedding-001'],
    note: 'Gemini 的 OpenAI 兼容层为 beta。',
  },
  {
    id: 'qwen',
    name: '阿里云百炼（通义千问）',
    region: '国内',
    baseUrl: 'https://dashscope.aliyuncs.com/compatible-mode/v1',
    defaultModel: 'text-embedding-v3',
    models: ['text-embedding-v3', 'text-embedding-v4'],
    note: '国际站请把域名换成 dashscope-intl.aliyuncs.com。',
  },
  {
    id: 'siliconflow',
    name: '硅基流动 SiliconFlow',
    region: '国内',
    baseUrl: 'https://api.siliconflow.cn/v1',
    defaultModel: 'Qwen/Qwen3-Embedding-0.6B',
    models: [
      'Qwen/Qwen3-Embedding-0.6B',
      'Qwen/Qwen3-Embedding-4B',
      'Qwen/Qwen3-Embedding-8B',
      'BAAI/bge-m3',
      'BAAI/bge-large-zh-v1.5',
    ],
    note: '开源模型首选：Qwen3-Embedding-0.6B（中文强、CPU/核显可跑），4B/8B 需 GPU；bge-m3 无需查询指令前缀，中英混排与长文档更省心。',
  },
  {
    id: 'glm',
    name: '智谱 GLM（BigModel）',
    region: '国内',
    baseUrl: 'https://open.bigmodel.cn/api/paas/v4',
    defaultModel: 'embedding-3',
    models: ['embedding-3'],
  },
  {
    id: 'qianfan',
    name: '百度千帆',
    region: '国内',
    baseUrl: 'https://qianfan.baidubce.com/v2',
    defaultModel: 'bge-large-zh',
    models: ['bge-large-zh', 'embedding-v1', 'qwen3-embedding-0.6b'],
  },
  {
    id: 'ollama',
    name: 'Ollama（本地）',
    region: '本地',
    baseUrl: 'http://127.0.0.1:11434/v1',
    defaultModel: 'qwen3-embedding:0.6b',
    models: [
      'qwen3-embedding:0.6b',
      'qwen3-embedding:4b',
      'qwen3-embedding:8b',
      'bge-m3',
      'embeddinggemma',
      'nomic-embed-text',
    ],
    keyOptional: true,
    note: '本地 Embedding 模型无需真实 Key，API Key 可留空。先执行 ollama pull <模型名>。中文知识库推荐 qwen3-embedding:0.6b（质量最佳，4b/8b 需 GPU）或 bge-m3（成熟稳定、无需指令前缀）；embeddinggemma 为轻量备选；nomic-embed-text 偏英文，中文效果弱。更换模型后需重建知识库索引。',
  },
]

/** Trims whitespace, trailing slashes and lower-cases a Base URL for matching. */
export function normalizeBaseUrl(url: string | null | undefined): string {
  return (url ?? '').trim().replace(/\/+$/, '').toLowerCase()
}

export function findChatProvider(id: string | null | undefined): ChatProviderPreset | undefined {
  return chatProviders.find((provider) => provider.id === id)
}

export function findEmbeddingProvider(id: string | null | undefined): EmbeddingProviderPreset | undefined {
  return embeddingProviders.find((provider) => provider.id === id)
}

/** Resolves which chat provider option matches a saved Base URL. */
export function resolveChatSelection(baseUrl: string | null | undefined): string {
  const normalized = normalizeBaseUrl(baseUrl)
  if (!normalized) return CUSTOM_PROVIDER_ID
  return chatProviders.find((provider) => normalizeBaseUrl(provider.baseUrl) === normalized)?.id ?? CUSTOM_PROVIDER_ID
}

/** Resolves which embedding provider option matches a saved Base URL (empty URL = reuse chat config). */
export function resolveEmbeddingSelection(baseUrl: string | null | undefined): string {
  const normalized = normalizeBaseUrl(baseUrl)
  if (!normalized) return REUSE_PROVIDER_ID
  return (
    embeddingProviders.find((provider) => normalizeBaseUrl(provider.baseUrl) === normalized)?.id ?? CUSTOM_PROVIDER_ID
  )
}
