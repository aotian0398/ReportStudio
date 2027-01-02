import { invoke } from '@tauri-apps/api/core'
import { open as openDialog } from '@tauri-apps/plugin-dialog'
import { openPath as tauriOpenPath, revealItemInDir } from '@tauri-apps/plugin-opener'
import { authorizedFetch, isTauri, resolveBackendConnection } from './backend'
import { blobToBase64 } from './base64'
import { isEnterpriseMode, markEnterpriseSessionExpired } from './enterprise'
import { createSseParser } from './sse'
import type {
  ConnectionInput,
  ConnectionTestResult,
  ConnectionView,
  HealthInfo,
  KnowledgeStatus,
  KnowledgeView,
  PendingToolApproval,
  RunEvent,
  RunRecord,
  SessionRecord,
  SettingsUpdate,
  SettingsView,
  WorkspaceInfo,
} from './types'

export { isTauri }

export async function request<T>(path: string, init?: RequestInit): Promise<T> {
  const connection = await resolveBackendConnection()
  const headers = new Headers(init?.headers)
  if (!headers.has('Content-Type')) headers.set('Content-Type', 'application/json')
  const response = await authorizedFetch(connection, path, { ...init, headers })
  if (!response.ok) {
    let message = `请求失败（${response.status}）`
    try {
      const body = await response.json()
      if (body?.error) message = body.error
    } catch {
      // keep the default message
    }
    if (response.status === 401 && isEnterpriseMode()) markEnterpriseSessionExpired()
    throw new Error(message)
  }
  const text = await response.text()
  return (text ? JSON.parse(text) : null) as T
}

async function fetchFile(runId: string, name: string): Promise<Response> {
  const connection = await resolveBackendConnection()
  const response = await authorizedFetch(
    connection,
    `/api/runs/${encodeURIComponent(runId)}/files/${encodeURIComponent(name)}`,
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

  /** Desktop only: current / default / persisted local workspace directory. */
  workspaceInfo: () => invoke<WorkspaceInfo>('get_workspace_info'),
  /** Desktop only: persists the workspace and restarts the local sidecar ('' resets to default). */
  setWorkspaceDirectory: (path: string) => invoke<WorkspaceInfo>('set_workspace_directory', { path }),
  /** Desktop only: native folder picker for the workspace directory. */
  pickWorkspaceDirectory: async (defaultPath?: string): Promise<string | null> => {
    if (!isTauri) return null
    const selected = await openDialog({
      directory: true,
      multiple: false,
      title: '选择工作区目录',
      defaultPath: defaultPath || undefined,
    })
    return selected ? String(selected) : null
  },

  connections: () => request<ConnectionView[]>('/api/connections'),
  saveConnection: (input: ConnectionInput) =>
    request<ConnectionView>('/api/connections', { method: 'POST', body: JSON.stringify(input) }),
  deleteConnection: (id: string) =>
    request<{ ok: boolean }>(`/api/connections/${encodeURIComponent(id)}`, { method: 'DELETE' }),
  testConnection: (input: Partial<ConnectionInput> & { id?: string }) =>
    request<ConnectionTestResult>('/api/connections/test', { method: 'POST', body: JSON.stringify(input) }),

  knowledge: () => request<KnowledgeView>('/api/knowledge'),
  /** Local mode: the sidecar copies files from the same machine by path. */
  addKnowledgeFiles: (paths: string[]) =>
    request<{ added: string[]; count: number }>('/api/knowledge/files', { method: 'POST', body: JSON.stringify({ paths }) }),
  /** Enterprise mode: expands a picked file / folder into supported knowledge files (Rust helper). */
  expandKnowledgePaths: async (path: string): Promise<string[]> => {
    if (!isTauri) return [path]
    return invoke<string[]>('collect_knowledge_paths', { path })
  },
  /** Enterprise mode: reads picked files and uploads them as multipart/form-data to the server. */
  uploadKnowledgeFiles: async (paths: string[]): Promise<{ added: string[]; count: number }> => {
    const form = new FormData()
    for (const path of paths) {
      const bytes = await invoke<ArrayBuffer>('read_knowledge_file', { path })
      const name = path.split(/[\\/]/).filter(Boolean).pop() ?? 'document'
      form.append('files', new Blob([bytes]), name)
    }
    const connection = await resolveBackendConnection()
    const response = await authorizedFetch(connection, '/api/knowledge/files', { method: 'POST', body: form })
    if (!response.ok) {
      let message = `上传失败（${response.status}）`
      try {
        const body = await response.json()
        if (body?.error) message = body.error
      } catch {
        // keep the default message
      }
      if (response.status === 401 && isEnterpriseMode()) markEnterpriseSessionExpired()
      throw new Error(message)
    }
    return (await response.json()) as { added: string[]; count: number }
  },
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
  /** Enterprise per-call tool approval (owner / data manager). */
  approveTool: (runId: string, approved: boolean, feedback?: string | null) =>
    request<{ ok: boolean }>(`/api/runs/${encodeURIComponent(runId)}/approve-tool`, {
      method: 'POST',
      body: JSON.stringify({ approved, feedback: feedback || null }),
    }),
  /** Enterprise tenant-wide queue of runs waiting for tool approval (403 for non-managers). */
  pendingApprovals: () => request<PendingToolApproval[]>('/api/approvals/pending'),
  cancelRun: (runId: string) =>
    request<{ ok: boolean }>(`/api/runs/${encodeURIComponent(runId)}/cancel`, { method: 'POST' }),
  runFileText: async (runId: string, name: string) => (await fetchFile(runId, name)).text(),
  runFileBlob: async (runId: string, name: string) => (await fetchFile(runId, name)).blob(),

  /** Streams a run's events (replay + live) with the bearer token; resolves when the stream ends. */
  streamRunEvents: async (runId: string, onEvent: (event: RunEvent) => void, signal: AbortSignal) => {
    const connection = await resolveBackendConnection()
    const response = await authorizedFetch(connection, `/api/runs/${encodeURIComponent(runId)}/events`, {
      headers: { Accept: 'text/event-stream' },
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

  /**
   * Enterprise mode (Tauri): the report was downloaded as a Blob; save it into a temporary folder
   * via Rust and open it with the system default application. Returns false outside enterprise Tauri.
   */
  openReportInSystemApp: async (name: string, blob: Blob): Promise<boolean> => {
    if (!isTauri || !isEnterpriseMode()) return false
    const base64 = await blobToBase64(blob)
    await invoke<string>('open_report_temp_file', { name, base64 })
    return true
  },

  /**
   * Opens a generated file with the system default app. Local mode opens the workspace path
   * directly; enterprise mode returns false so callers download the authenticated blob instead
   * (server paths do not exist on this machine).
   */
  openLocalPath: async (path: string): Promise<boolean> => {
    if (!isTauri || isEnterpriseMode()) return false
    await tauriOpenPath(path)
    return true
  },

  /** Reveals a file in the system file manager. Local mode only; returns false elsewhere. */
  revealLocalPath: async (path: string): Promise<boolean> => {
    if (!isTauri || isEnterpriseMode()) return false
    await revealItemInDir(path)
    return true
  },
}
