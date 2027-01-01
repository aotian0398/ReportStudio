import { invoke } from '@tauri-apps/api/core'
import type { BackendInfo, BackendStatus } from './types'

export const isTauri = typeof window !== 'undefined' && '__TAURI_INTERNALS__' in window

/**
 * How the webview reaches its backend. Local mode uses the Tauri sidecar with a per-launch static
 * token; the enterprise mode will provide a remote base URL plus a token provider that refreshes
 * short-lived access tokens.
 */
export interface BackendConnection {
  /** Base URL without a trailing slash, e.g. http://127.0.0.1:5000 */
  baseUrl: string
  /**
   * Optional prefix for API routes. Local mode serves /api/* directly; the enterprise server
   * mounts the desktop contract under /api/biagent, so requests to /api/settings become
   * {baseUrl}/api/biagent/settings while OAuth stays at {baseUrl}/oauth/*.
   */
  apiPrefix?: string
  /** Display info; workspace / port are empty for remote servers. */
  info: BackendInfo
  /** Returns the current bearer token. Called for every request. */
  token(): Promise<string>
  /** Called once after a 401 to obtain a fresh token; null means the session cannot be refreshed. */
  refreshToken?(): Promise<string | null>
}

/** Static bearer token provider (local sidecar and browser dev server). */
export function staticTokenProvider(token: string): () => Promise<string> {
  return async () => token
}

function stripTrailingSlash(url: string): string {
  return url.replace(/\/+$/, '')
}

export function fromBackendInfo(info: BackendInfo): BackendConnection {
  const baseUrl = stripTrailingSlash(info.baseUrl)
  return {
    baseUrl,
    info: { ...info, baseUrl },
    token: staticTokenProvider(info.token),
  }
}

/** Connects to the local backend: the Tauri sidecar in the desktop app, VITE_BIAGENT_* in browser dev mode. */
async function resolveLocalConnection(): Promise<BackendConnection> {
  if (isTauri) {
    for (let attempt = 0; attempt < 150; attempt++) {
      const status = await invoke<BackendStatus>('backend_status')
      if (status.info) return fromBackendInfo(status.info)
      if (status.error) throw new Error(status.error)
      await new Promise((resolve) => setTimeout(resolve, 200))
    }
    throw new Error('本地服务启动超时：请检查 ReportStudio BI Agent 后端是否可执行。')
  }
  const baseUrl = (import.meta.env.VITE_BIAGENT_URL as string | undefined) ?? 'http://127.0.0.1:5273'
  const token = (import.meta.env.VITE_BIAGENT_TOKEN as string | undefined) ?? 'dev-token'
  return fromBackendInfo({ baseUrl, token, workspace: '', port: 0 })
}

let resolver: () => Promise<BackendConnection> = resolveLocalConnection
let pending: Promise<BackendConnection> | null = null

/** Replaces how the app reaches its backend (enterprise mode / tests). Pass null to restore local mode. */
export function setBackendResolver(next: (() => Promise<BackendConnection>) | null): void {
  resolver = next ?? resolveLocalConnection
  pending = null
}

/** Resolves (and caches) the active backend connection. Failed attempts are not cached. */
export async function resolveBackendConnection(): Promise<BackendConnection> {
  if (!pending) {
    pending = resolver().catch((error) => {
      pending = null
      throw error
    })
  }
  return pending
}

/** Resolves an API path against the connection, applying the optional enterprise API prefix. */
export function resolveBackendPath(connection: BackendConnection, path: string): string {
  if (/^https?:\/\//i.test(path)) return path
  if (connection.apiPrefix && path.startsWith('/api/')) {
    return connection.baseUrl + connection.apiPrefix.replace(/\/+$/, '') + path.slice(4)
  }
  return connection.baseUrl + path
}

/**
 * Sends a request with the connection's bearer token and, on 401, refreshes the token once and
 * retries. All API helpers and the SSE stream go through this so enterprise token refresh works
 * everywhere without touching individual call sites.
 */
export async function authorizedFetch(
  connection: BackendConnection,
  path: string,
  init: RequestInit = {},
): Promise<Response> {
  const url = resolveBackendPath(connection, path)
  const send = (token: string) => {
    const headers = new Headers(init.headers)
    headers.set('Authorization', `Bearer ${token}`)
    return fetch(url, { ...init, headers })
  }
  const response = await send(await connection.token())
  if (response.status === 401 && connection.refreshToken) {
    const refreshed = await connection.refreshToken()
    if (refreshed) return send(refreshed)
  }
  return response
}
