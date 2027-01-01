import { describe, expect, it } from 'vitest'
import {
  CUSTOM_PROVIDER_ID,
  REUSE_PROVIDER_ID,
  chatProviders,
  embeddingProviders,
  findChatProvider,
  normalizeBaseUrl,
  resolveChatSelection,
  resolveEmbeddingSelection,
} from './providers'

describe('model provider presets', () => {
  it('ships unique ids, valid URLs and a default model listed in the options', () => {
    for (const [label, list] of [
      ['chat', chatProviders],
      ['embedding', embeddingProviders],
    ] as const) {
      const ids = list.map((provider) => provider.id)
      expect(new Set(ids).size, `${label} ids must be unique`).toBe(ids.length)
      for (const provider of list) {
        expect(provider.baseUrl, `${label}:${provider.id}`).toMatch(/^https?:\/\//)
        expect(provider.models, `${label}:${provider.id}`).toContain(provider.defaultModel)
        expect(provider.models.length, `${label}:${provider.id}`).toBeGreaterThan(0)
      }
    }
  })

  it('contains common domestic and international providers', () => {
    const chatIds = chatProviders.map((provider) => provider.id)
    for (const id of ['deepseek', 'qwen', 'glm', 'kimi', 'siliconflow', 'volcengine', 'hunyuan', 'qianfan']) {
      expect(chatIds).toContain(id)
    }
    for (const id of ['openai', 'anthropic', 'gemini', 'openrouter', 'mistral', 'ollama']) {
      expect(chatIds).toContain(id)
    }
    const embeddingIds = embeddingProviders.map((provider) => provider.id)
    for (const id of ['openai', 'qwen', 'siliconflow', 'glm', 'ollama']) {
      expect(embeddingIds).toContain(id)
    }
  })

  it('matches saved base urls regardless of trailing slash, case or whitespace', () => {
    expect(normalizeBaseUrl(' https://API.DeepSeek.com/v1/// ')).toBe('https://api.deepseek.com/v1')
    expect(resolveChatSelection('https://api.deepseek.com/v1/')).toBe('deepseek')
    expect(resolveChatSelection('https://dashscope.aliyuncs.com/compatible-mode/v1')).toBe('qwen')
    expect(resolveChatSelection('https://api.anthropic.com/v1/')).toBe('anthropic')
    expect(resolveChatSelection('https://generativelanguage.googleapis.com/v1beta/openai')).toBe('gemini')
    expect(resolveChatSelection('https://my-gateway.example.com/v1')).toBe(CUSTOM_PROVIDER_ID)
    expect(resolveChatSelection('')).toBe(CUSTOM_PROVIDER_ID)
    expect(findChatProvider('deepseek')?.defaultModel).toBe('deepseek-v4-pro')
  })

  it('resolves embedding selection to reuse, preset or custom', () => {
    expect(resolveEmbeddingSelection('')).toBe(REUSE_PROVIDER_ID)
    expect(resolveEmbeddingSelection('   ')).toBe(REUSE_PROVIDER_ID)
    expect(resolveEmbeddingSelection('https://api.siliconflow.cn/v1/')).toBe('siliconflow')
    expect(resolveEmbeddingSelection('https://open.bigmodel.cn/api/paas/v4')).toBe('glm')
    expect(resolveEmbeddingSelection('https://embed.example.com/v1')).toBe(CUSTOM_PROVIDER_ID)
  })
})
