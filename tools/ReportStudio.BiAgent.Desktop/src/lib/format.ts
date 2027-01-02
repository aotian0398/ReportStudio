export function formatDuration(ms: number): string {
  if (!Number.isFinite(ms) || ms <= 0) return '0 秒'
  if (ms < 1000) return `${Math.round(ms)} 毫秒`
  const seconds = ms / 1000
  if (seconds < 60) return `${seconds.toFixed(seconds < 10 ? 1 : 0)} 秒`
  const minutes = Math.floor(seconds / 60)
  const rest = Math.round(seconds % 60)
  return `${minutes} 分 ${rest} 秒`
}

export function formatSize(bytes: number): string {
  if (!Number.isFinite(bytes) || bytes <= 0) return '0 B'
  if (bytes < 1024) return `${bytes} B`
  if (bytes < 1024 * 1024) return `${(bytes / 1024).toFixed(1)} KB`
  return `${(bytes / 1024 / 1024).toFixed(1)} MB`
}

export function formatTime(iso?: string | null): string {
  if (!iso) return ''
  const date = new Date(iso)
  if (Number.isNaN(date.getTime())) return iso
  const pad = (value: number) => String(value).padStart(2, '0')
  return `${date.getFullYear()}-${pad(date.getMonth() + 1)}-${pad(date.getDate())} ${pad(date.getHours())}:${pad(date.getMinutes())}`
}

export function isTerminalStatus(status?: string | null): boolean {
  return status === 'succeeded' || status === 'failed' || status === 'cancelled'
}

export function runStatusLabel(status?: string | null): string {
  switch (status) {
    case 'queued': return '排队中'
    case 'running': return '执行中'
    case 'awaiting_confirmation': return '等待确认计划'
    case 'awaiting_approval': return '等待管理员审批'
    case 'succeeded': return '已完成'
    case 'failed': return '失败'
    case 'cancelled': return '已取消'
    default: return status ?? ''
  }
}

export function runStatusColor(status?: string | null): string {
  switch (status) {
    case 'succeeded': return 'success'
    case 'failed': return 'error'
    case 'cancelled': return 'grey'
    case 'awaiting_confirmation': return 'warning'
    case 'awaiting_approval': return 'warning'
    case 'running': return 'primary'
    default: return 'grey'
  }
}

export function artifactKindLabel(kind: string): string {
  switch (kind) {
    case 'metric': return '度量'
    case 'table': return '表格'
    case 'datasource': return '数据源'
    case 'dashboard': return '看板'
    case 'template': return '模板'
    case 'schedule': return '定时任务'
    case 'alert': return '告警'
    case 'parameter': return '参数'
    default: return kind
  }
}

export function formatLabel(format: string): string {
  return ({ html: 'HTML', docx: 'DOCX', pdf: 'PDF', pptx: 'PPTX' } as Record<string, string>)[format] ?? format.toUpperCase()
}

export function autonomyLabel(autonomy: string): string {
  return autonomy === 'confirm-plan' ? '计划确认' : '全自动'
}
