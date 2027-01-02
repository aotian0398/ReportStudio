export interface BackendInfo {
  baseUrl: string
  token: string
  workspace: string
  port: number
}

export interface BackendStatus {
  ready: boolean
  error: string | null
  info: BackendInfo | null
}

export interface WorkspaceInfo {
  /** Effective workspace directory (environment override > saved setting > default). */
  path: string
  defaultPath: string
  configuredPath: string
  /** Non-empty when BIAGENT_WORKSPACE overrides the in-app setting. */
  envOverride: string
}

export interface SettingsView {
  workspace: string
  model: string
  baseUrl: string
  apiKeyConfigured: boolean
  embeddingModel: string
  embeddingBaseUrl: string
  embeddingApiKeyConfigured: boolean
  autonomy: string
  formats: string[]
  maxSteps: number
  maxToolResultChars: number
  temperature: number
  timeoutSeconds: number
  language: string
  instructions: string
  configured: boolean
  embeddingConfigured: boolean
}

export interface SettingsUpdate {
  model?: string
  baseUrl?: string
  apiKey?: string
  clearApiKey?: boolean
  embeddingModel?: string
  embeddingBaseUrl?: string
  embeddingApiKey?: string
  clearEmbeddingApiKey?: boolean
  autonomy?: string
  formats?: string[]
  maxSteps?: number
  maxToolResultChars?: number
  temperature?: number
  timeoutSeconds?: number
  language?: string
  instructions?: string
}

export interface ConnectionView {
  id: string
  name: string
  type: string
  project: string
  description?: string | null
  filePath: string
  hasConnectionString: boolean
  updatedAt: string
}

export interface ConnectionInput {
  id?: string
  name?: string
  type: string
  connectionString?: string
  filePath?: string
  project?: string
  description?: string
}

export interface ConnectionTestResult {
  ok: boolean
  message?: string | null
  version?: string | null
}

export interface KnowledgeStatus {
  indexing: boolean
  phase: string
  currentFile?: string | null
  progress: number
  totalDocuments: number
  totalChunks: number
  embeddedChunks: number
  embeddingConfigured: boolean
  embeddingModel: string
  lastIndexedAt?: string | null
  lastError?: string | null
}

export interface KnowledgeDocument {
  path: string
  title: string
  size: number
  mtime: number
  chunks: number
  embedded: boolean
  error?: string | null
  updatedAt: string
}

export interface KnowledgeView {
  status: KnowledgeStatus
  documents: KnowledgeDocument[]
}

export interface PlanItem {
  title: string
  detail?: string | null
}

export interface ReportPlan {
  title: string
  period?: string | null
  scope?: string | null
  dataSources: string[]
  metrics: PlanItem[]
  sections: PlanItem[]
  assumptions: string[]
  openQuestions: string[]
  outputs: string[]
  rawJson?: string | null
}

export interface AgentStep {
  index: number
  name: string
  title: string
  status: string
  summary?: string | null
  arguments?: string | null
  at?: string | null
}

export interface SavedArtifact {
  kind: string
  action: string
  id: string
  name: string
  message?: string | null
}

export interface RenderedFile {
  kind: string
  format: string
  name: string
  absolutePath: string
  relativePath: string
  size: number
}

export interface RunRecord {
  id: string
  sessionId: string
  prompt: string
  status: string
  autonomy: string
  formats: string[]
  model: string
  createdAt: string
  updatedAt: string
  finishedAt?: string | null
  elapsedMs: number
  modelCalls: number
  truncated: boolean
  reply: string
  steps: AgentStep[]
  plan?: ReportPlan | null
  planFeedback?: string | null
  artifacts: SavedArtifact[]
  outputs: RenderedFile[]
  error?: string | null
  outputDir: string
  /** Enterprise per-call tool approval (status awaiting_approval). */
  pendingToolName?: string | null
  pendingToolTitle?: string | null
  pendingToolArguments?: string | null
  pendingToolReason?: string | null
}

export interface PendingToolApproval {
  id: string
  userId: string
  prompt: string
  pendingToolName: string
  pendingToolTitle?: string | null
  pendingToolArguments?: string | null
  pendingToolReason?: string | null
  updatedAt: string
}

export interface SessionMessage {
  role: string
  content: string
  runId?: string | null
  at?: string
}

export interface SessionRecord {
  id: string
  title: string
  createdAt: string
  updatedAt: string
  messages: SessionMessage[]
  runIds: string[]
}

export interface RunEvent {
  seq: number
  type: string
  data: any
  at?: string
}

export interface ChatMessage {
  key: string
  role: 'user' | 'assistant'
  content: string
  runId?: string | null
  run?: RunRecord | null
}

export interface HealthInfo {
  name: string
  version: string
  workspace: string
  configured: boolean
  embeddingConfigured: boolean
  autonomy: string
  formats: string[]
}
