import { invoke } from '@tauri-apps/api/core'
import { open as openDialog } from '@tauri-apps/plugin-dialog'
import { openPath as tauriOpenPath, revealItemInDir } from '@tauri-apps/plugin-opener'
import { createSseParser } from './sse'
import type {
  BackendInfo,
  BackendStatus,
  ConnectionInput,
  ConnectionTestResult,
  ConnectionView,
  HealthInfo,
  KnowledgeStatus,
  KnowledgeView,
  RunEvent,
  RunRecord,
  SessionRecord,
  SettingsUpdate,
  SettingsView,
} from './types'

export const isTauri = typeof window !== 'undefined' && '__TAURI_INTERNALS__' in window

let backend: BackendInfo | null = null

/** Connects to the local backend: the Tauri sidecar in the desktop app, VITE_BIAGENT_* in browser dev mode. */
export async function resolveBackend(): Promise<BackendInfo> {
  if (backend) return backend
  if (isTauri) {
    for (let attempt = 0; attempt < 150; attempt++) {
      const status = await invoke<BackendStatus>('backend_status')
      if (status.info) {
        backend = status.info
        return backend
      }
      if (status.error) throw new Error(status.error)
      await new Promise((resolve) => setTimeout(resolve, 200))
    }
    throw new Error('本地服务启动超时：请检查 ReportStudio BI Agent 后端是否可执行。')
  }
  const baseUrl = (import.meta.env.VITE_BIAGENT_URL as string | undefined) ?? 'http://127.0.0.1:5273'
  const token = (import.meta.env.VITE_BIAGENT_TOKEN as string | undefined) ?? 'dev-token'
  backend = { baseUrl, token, workspace: '', port: 0 }
  return backend
}

export async function request<T>(path: string, init?: RequestInit): Promise<T> {
  const info = await resolveBackend()
  const response = await fetch(info.baseUrl + path, {
    ...init,
    headers: {
      'Content-Type': 'application/json',
      Authorization: `Bearer ${info.token}`,
      ...(init?.headers ?? {}),
    },
  })
  if (!response.ok) {
    let message = `请求失败（${response.status}）`
    try {
      const body = await response.json()
      if (body?.error) message = body.error
    } catch {
      // keep the default message
    }
    throw new Error(message)
  }
  const text = await response.text()
  return (text ? JSON.parse(text) : null) as T
}

async function fetchFile(runId: string, name: string): Promise<Response> {
  const info = await resolveBackend()
  const response = await fetch(
    `${info.baseUrl}/api/runs/${encodeURIComponent(runId)}/files/${encodeURIComponent(name)}`,
    { headers: { Authorization: `Bearer ${info.token}` } },
  )
  if (!response.ok) throw new Error(`读取文件失败（${response.status}）`)
  return response
}

export const api = {
  health: () => request<HealthInfo>('/api/health'),

  settings: () => request<SettingsView>('/api/settings'),
  updateSettings: (update: SettingsUpdate) =>
    request<SettingsView>('/api/settings', { method: 'PUT', body: JSON.stringify(update) }),
  testModel: () =>
    request<{ ok: boolean; model?: string; reply?: string; error?: string }>('/api/settings/test-model', { method: 'POST' }),
  testEmbedding: () =>
    request<{ ok: boolean; model?: string; dimensions?: number; error?: string }>('/api/settings/test-embedding', { method: 'POST' }),

  connections: () => request<ConnectionView[]>('/api/connections'),
  saveConnection: (input: ConnectionInput) =>
    request<ConnectionView>('/api/connections', { method: 'POST', body: JSON.stringify(input) }),
  deleteConnection: (id: string) =>
    request<{ ok: boolean }>(`/api/connections/${encodeURIComponent(id)}`, { method: 'DELETE' }),
  testConnection: (input: Partial<ConnectionInput> & { id?: string }) =>
    request<ConnectionTestResult>('/api/connections/test', { method: 'POST', body: JSON.stringify(input) }),

  knowledge: () => request<KnowledgeView>('/api/knowledge'),
  addKnowledgeFiles: (paths: string[]) =>
    request<{ added: string[]; count: number }>('/api/knowledge/files', { method: 'POST', body: JSON.stringify({ paths }) }),
  reindexKnowledge: (force = false) =>
    request<KnowledgeStatus>('/api/knowledge/reindex', { method: 'POST', body: JSON.stringify({ force }) }),
  deleteKnowledgeDocument: (path: string) =>
    request<{ ok: boolean }>(`/api/knowledge/document?path=${encodeURIComponent(path)}`, { method: 'DELETE' }),

  sessions: () => request<SessionRecord[]>('/api/sessions'),
  session: (id: string) => request<SessionRecord>(`/api/sessions/${encodeURIComponent(id)}`),
  runs: (limit = 50) => request<RunRecord[]>(`/api/runs?limit=${limit}`),
  run: (id: string) => request<RunRecord>(`/api/runs/${encodeURIComponent(id)}`),
  startRun: (input: { prompt: string; sessionId?: string | null; autonomy?: string; formats?: string[] }) =>
    request<RunRecord>('/api/runs', { method: 'POST', body: JSON.stringify(input) }),
  confirmPlan: (runId: string, approved: boolean, feedback?: string | null) =>
    request<{ ok: boolean }>(`/api/runs/${encodeURIComponent(runId)}/confirm`, {
      method: 'POST',
      body: JSON.stringify({ approved, feedback: feedback || null }),
    }),
  cancelRun: (runId: string) =>
    request<{ ok: boolean }>(`/api/runs/${encodeURIComponent(runId)}/cancel`, { method: 'POST' }),
  runFileText: async (runId: string, name: string) => (await fetchFile(runId, name)).text(),
  runFileBlob: async (runId: string, name: string) => (await fetchFile(runId, name)).blob(),

  /** Streams a run's events (replay + live) with the bearer token; resolves when the stream ends. */
  streamRunEvents: async (runId: string, onEvent: (event: RunEvent) => void, signal: AbortSignal) => {
    const info = await resolveBackend()
    const response = await fetch(`${info.baseUrl}/api/runs/${encodeURIComponent(runId)}/events`, {
      headers: { Authorization: `Bearer ${info.token}`, Accept: 'text/event-stream' },
      signal,
    })
    if (!response.ok || !response.body) throw new Error(`事件流连接失败（${response.status}）`)
    const feed = createSseParser((message) => {
      if (!message.data || message.event === 'ping') return
      try {
        onEvent(JSON.parse(message.data) as RunEvent)
      } catch {
        // malformed event payloads are ignored
      }
    })
    const reader = response.body.getReader()
    const decoder = new TextDecoder()
    try {
      while (true) {
        const { value, done } = await reader.read()
        if (done) break
        feed(decoder.decode(value, { stream: true }))
      }
      feed(decoder.decode())
    } finally {
      reader.releaseLock()
    }
  },

  /** Lets the user pick knowledge files / a folder (native dialog in Tauri, path prompt in browser dev mode). */
  pickKnowledgePaths: async (directory: boolean): Promise<string[]> => {
    if (isTauri) {
      if (directory) {
        const selected = await openDialog({ directory: true, multiple: false, title: '选择知识库文件夹' })
        return selected ? [String(selected)] : []
      }
      const selected = await openDialog({
        multiple: true,
        title: '选择知识库文档',
        filters: [{ name: '知识文档', extensions: ['md', 'markdown', 'txt', 'csv', 'html', 'htm', 'docx', 'xlsx', 'xlsm', 'pptx'] }],
      })
      if (Array.isArray(selected)) return selected.map(String)
      return selected ? [String(selected)] : []
    }
    const input = window.prompt(
      directory ? '输入要加入知识库的文件夹绝对路径' : '输入要加入知识库的文件绝对路径（多个用换行分隔）',
    )
    return (input ?? '').split('\n').map((item) => item.trim()).filter(Boolean)
  },

  /** Opens a generated file with the system default app (Tauri). Returns false in browser dev mode. */
  openLocalPath: async (path: string): Promise<boolean> => {
    if (!isTauri) return false
    await tauriOpenPath(path)
    return true
  },

  /** Reveals a file in the system file manager (Tauri). Returns false in browser dev mode. */
  revealLocalPath: async (path: string): Promise<boolean> => {
    if (!isTauri) return false
    await revealItemInDir(path)
    return true
  },
}
