import { invoke } from '@tauri-apps/api/core'
import { reactive } from 'vue'
import { isTauri, setBackendResolver, type BackendConnection } from './backend'

export type AppMode = 'local' | 'enterprise'

export interface AppModeConfig {
  mode: AppMode
  serverUrl: string
}

export const OAUTH_CLIENT_ID = 'reportstudio-desktop'
export const OAUTH_SCOPE = 'openid profile'

export interface SessionTokens {
  accessToken: string
  refreshToken: string | null
  expiresAt: number
}

export interface SecretStore {
  get(key: string): Promise<string | null>
  set(key: string, value: string): Promise<void>
  delete(key: string): Promise<void>
}

/** Refresh tokens live in Windows Credential Manager, never in localStorage or on disk. */
export const tauriSecretStore: SecretStore = {
  get: async (key) => (isTauri ? invoke<string | null>('secret_get', { key }) : null),
  set: async (key, value) => {
    if (isTauri) await invoke('secret_set', { key, value })
  },
  delete: async (key) => {
    if (isTauri) await invoke('secret_delete', { key })
  },
}

/** Reactive auth / mode state shared by App, the login gate and the settings page. */
export const enterpriseState = reactive({
  mode: 'local' as AppMode,
  serverUrl: '',
  loggedIn: false,
  loginBusy: false,
  error: '',
})

export class EnterpriseLoginRequiredError extends Error {
  constructor(message = '需要登录企业服务器。') {
    super(message)
    this.name = 'EnterpriseLoginRequiredError'
  }
}

export function isEnterpriseMode(): boolean {
  return enterpriseState.mode === 'enterprise'
}

export function errorMessage(error: unknown): string {
  return error instanceof Error ? error.message : String(error)
}

/**
 * Validates and normalizes an enterprise server base URL. Mirrors the Rust validation:
 * https is required (http only for loopback), credentials / query / fragment are rejected.
 */
export function normalizeServerUrl(value: string | null | undefined): string {
  const raw = (value ?? '').trim().replace(/\/+$/, '')
  if (!raw) throw new Error('请填写企业服务器地址。')
  let parsed: URL
  try {
    parsed = new URL(raw)
  } catch {
    throw new Error('企业服务器地址不是合法的 URL。')
  }
  if (parsed.protocol !== 'https:' && parsed.protocol !== 'http:') {
    throw new Error('企业服务器地址必须以 https:// 或 http:// 开头。')
  }
  if (parsed.username || parsed.password) {
    throw new Error('企业服务器地址不能包含用户名或密码。')
  }
  const loopback = parsed.hostname === 'localhost' || parsed.hostname === '127.0.0.1' || parsed.hostname === '[::1]' || parsed.hostname === '::1'
  if (parsed.protocol === 'http:' && !loopback) {
    throw new Error('企业服务器必须使用 https://（仅本机调试允许 http://localhost 或 http://127.0.0.1）。')
  }
  if (parsed.search || parsed.hash) {
    throw new Error('企业服务器地址不能包含查询参数或锚点。')
  }
  return raw
}

/** Credential Manager account name for a server's refresh token ("enterprise:" prefix is enforced in Rust). */
export function refreshSecretKey(serverUrl: string): string {
  return `enterprise:refresh_token:${serverUrl.trim().replace(/\/+$/, '')}`
}

function base64UrlEncode(bytes: Uint8Array): string {
  let binary = ''
  for (const byte of bytes) binary += String.fromCharCode(byte)
  return btoa(binary).replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/g, '')
}

function randomUrlSafe(byteLength: number): string {
  const bytes = new Uint8Array(byteLength)
  crypto.getRandomValues(bytes)
  return base64UrlEncode(bytes)
}

export interface PkcePair {
  verifier: string
  challenge: string
}

/** PKCE (RFC 7636) S256 pair. */
export async function createPkcePair(): Promise<PkcePair> {
  const verifier = randomUrlSafe(48)
  const digest = await crypto.subtle.digest('SHA-256', new TextEncoder().encode(verifier))
  const challenge = base64UrlEncode(new Uint8Array(digest))
  return { verifier, challenge }
}

export function createOAuthState(): string {
  return randomUrlSafe(24)
}

/** Authorization Code + PKCE URL on the enterprise server; the page collects OpenLDAP credentials. */
export function buildAuthorizeUrl(serverUrl: string, redirectUri: string, state: string, codeChallenge: string): string {
  const params = new URLSearchParams({
    response_type: 'code',
    client_id: OAUTH_CLIENT_ID,
    redirect_uri: redirectUri,
    scope: OAUTH_SCOPE,
    state,
    code_challenge: codeChallenge,
    code_challenge_method: 'S256',
  })
  return `${normalizeServerUrl(serverUrl)}/oauth/authorize?${params.toString()}`
}

/** Parses a standard OAuth2 token response (snake_case); accepts camelCase for convenience. */
export function parseTokenPayload(payload: unknown, now = Date.now()): SessionTokens {
  const body = (payload && typeof payload === 'object' ? payload : {}) as Record<string, unknown>
  const accessToken = typeof body.access_token === 'string' ? body.access_token : typeof body.accessToken === 'string' ? body.accessToken : ''
  if (!accessToken) {
    const detail = (typeof body.error_description === 'string' && body.error_description) || (typeof body.error === 'string' && body.error) || ''
    throw new Error(detail ? `登录响应错误：${detail}` : '登录响应缺少 access_token。')
  }
  const refreshToken =
    typeof body.refresh_token === 'string' ? body.refresh_token : typeof body.refreshToken === 'string' ? body.refreshToken : null
  const rawExpires = body.expires_in ?? body.expiresIn
  const expiresIn = typeof rawExpires === 'number' && Number.isFinite(rawExpires) && rawExpires > 0 ? rawExpires : 3600
  return { accessToken, refreshToken, expiresAt: now + expiresIn * 1000 }
}

async function readJson(response: Response): Promise<unknown> {
  try {
    const text = await response.text()
    return text ? JSON.parse(text) : {}
  } catch {
    return {}
  }
}

function tokenError(payload: unknown, fallback: string): string {
  const body = (payload && typeof payload === 'object' ? payload : {}) as Record<string, unknown>
  const detail = body.error_description ?? body.error
  return typeof detail === 'string' && detail ? `${fallback}：${detail}` : fallback
}

/**
 * Owns the in-memory access token and the refresh-token rotation for one enterprise server.
 * The refresh token is only read from / written to the injected SecretStore (Windows Credential
 * Manager in the desktop app), so it never appears in localStorage or webview storage.
 */
export class EnterpriseSession {
  readonly serverUrl: string
  readonly secrets: SecretStore
  private accessToken: string | null = null
  private expiresAt = 0
  private refreshInFlight: Promise<boolean> | null = null

  constructor(serverUrl: string, secrets: SecretStore = tauriSecretStore) {
    this.serverUrl = normalizeServerUrl(serverUrl)
    this.secrets = secrets
  }

  connection(): BackendConnection {
    return {
      baseUrl: this.serverUrl,
      apiPrefix: '/api/biagent',
      info: { baseUrl: this.serverUrl, token: '', workspace: '', port: 0 },
      token: () => this.ensureAccessToken(),
      refreshToken: () => this.forceRefresh(),
    }
  }

  setTokens(tokens: SessionTokens): void {
    this.accessToken = tokens.accessToken
    this.expiresAt = tokens.expiresAt
  }

  clear(): void {
    this.accessToken = null
    this.expiresAt = 0
  }

  /** Returns a valid access token, silently refreshing from the credential store when needed. */
  async ensureAccessToken(): Promise<string> {
    if (this.accessToken && Date.now() < this.expiresAt - 15_000) return this.accessToken
    const refreshed = await this.refresh()
    if (refreshed && this.accessToken) return this.accessToken
    throw new EnterpriseLoginRequiredError()
  }

  /** Silent restore on startup: returns false when no usable refresh token exists. */
  async restore(): Promise<boolean> {
    if (await this.refresh()) return true
    this.clear()
    return false
  }

  /** 401 retry hook used by authorizedFetch; never throws, returns null when refresh is impossible. */
  async forceRefresh(): Promise<string | null> {
    try {
      return (await this.refresh()) ? this.accessToken : null
    } catch {
      return null
    }
  }

  async exchangeAuthorizationCode(code: string, codeVerifier: string, redirectUri: string): Promise<SessionTokens> {
    const response = await fetch(`${this.serverUrl}/oauth/token`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/x-www-form-urlencoded', Accept: 'application/json' },
      body: new URLSearchParams({
        grant_type: 'authorization_code',
        code,
        redirect_uri: redirectUri,
        client_id: OAUTH_CLIENT_ID,
        code_verifier: codeVerifier,
      }).toString(),
    })
    const payload = await readJson(response)
    if (!response.ok) throw new Error(tokenError(payload, `换取登录令牌失败（${response.status}）`))
    const tokens = parseTokenPayload(payload)
    await this.storeRefreshToken(tokens)
    this.setTokens(tokens)
    return tokens
  }

  async storeRefreshToken(tokens: SessionTokens): Promise<void> {
    if (tokens.refreshToken) await this.secrets.set(refreshSecretKey(this.serverUrl), tokens.refreshToken)
  }

  async forgetRefreshToken(): Promise<void> {
    try {
      await this.secrets.delete(refreshSecretKey(this.serverUrl))
    } catch {
      // best effort: the server-side session may already be gone
    }
  }

  private async refresh(): Promise<boolean> {
    if (this.refreshInFlight) return this.refreshInFlight
    this.refreshInFlight = this.doRefresh().finally(() => {
      this.refreshInFlight = null
    })
    return this.refreshInFlight
  }

  private async doRefresh(): Promise<boolean> {
    const key = refreshSecretKey(this.serverUrl)
    const refreshToken = await this.secrets.get(key)
    if (!refreshToken) return false
    const response = await fetch(`${this.serverUrl}/oauth/token`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/x-www-form-urlencoded', Accept: 'application/json' },
      body: new URLSearchParams({
        grant_type: 'refresh_token',
        refresh_token: refreshToken,
        client_id: OAUTH_CLIENT_ID,
      }).toString(),
    })
    const payload = await readJson(response)
    if (!response.ok) {
      // invalid_grant / expired refresh token: drop the stored token and require a fresh login.
      if (response.status === 400 || response.status === 401) {
        await this.forgetRefreshToken()
        this.clear()
        return false
      }
      throw new Error(tokenError(payload, `刷新登录令牌失败（${response.status}）`))
    }
    const tokens = parseTokenPayload(payload)
    // Refresh-token rotation: persist the new token when the server issued one.
    if (tokens.refreshToken) await this.secrets.set(key, tokens.refreshToken)
    this.setTokens(tokens)
    return true
  }
}

let session: EnterpriseSession | null = null
let activeCallbackId: string | null = null

export function getEnterpriseSession(): EnterpriseSession | null {
  return session
}

/**
 * Called once before the Vue app mounts. In enterprise mode installs the remote backend resolver
 * and tries a silent refresh with the stored refresh token; local mode keeps the sidecar resolver.
 */
export async function bootstrapBackend(): Promise<void> {
  if (!isTauri) return
  try {
    const config = await invoke<AppModeConfig>('get_app_mode')
    enterpriseState.mode = config.mode === 'enterprise' ? 'enterprise' : 'local'
    enterpriseState.serverUrl = config.serverUrl || ''
    if (enterpriseState.mode !== 'enterprise') return
    session = new EnterpriseSession(enterpriseState.serverUrl)
    setBackendResolver(async () => session!.connection())
    try {
      enterpriseState.loggedIn = await session.restore()
    } catch (error) {
      enterpriseState.loggedIn = false
      enterpriseState.error = errorMessage(error)
    }
  } catch (error) {
    enterpriseState.mode = 'local'
    enterpriseState.error = errorMessage(error)
  }
}

/** Starts the browser PKCE login flow (loopback callback handled by the Rust shell). */
export async function loginEnterprise(): Promise<void> {
  if (!isTauri || !session) throw new Error('企业模式登录仅在桌面应用中可用。')
  if (enterpriseState.loginBusy) return
  enterpriseState.loginBusy = true
  enterpriseState.error = ''
  let callbackId: string | null = null
  try {
    const { verifier, challenge } = await createPkcePair()
    const stateParam = createOAuthState()
    const callback = await invoke<{ id: string; redirectUri: string }>('oauth_callback_start')
    activeCallbackId = callback.id
    callbackId = callback.id
    const authorizeUrl = buildAuthorizeUrl(session.serverUrl, callback.redirectUri, stateParam, challenge)
    await invoke('oauth_open_browser', { url: authorizeUrl })
    const result = await invoke<{ code?: string; state?: string; error?: string; errorDescription?: string }>('oauth_callback_wait', {
      id: callback.id,
      timeoutMs: 180_000,
    })
    activeCallbackId = null
    callbackId = null
    if (result.error) throw new Error(result.errorDescription || result.error || '企业登录被拒绝。')
    if (!result.code) throw new Error('登录回调缺少授权码。')
    if (result.state !== stateParam) throw new Error('登录回调状态校验失败，请重新登录。')
    await session.exchangeAuthorizationCode(result.code, verifier, callback.redirectUri)
    enterpriseState.loggedIn = true
    enterpriseState.error = ''
  } catch (error) {
    enterpriseState.error = errorMessage(error)
    throw error
  } finally {
    if (callbackId) {
      await invoke('oauth_callback_cancel', { id: callbackId }).catch(() => undefined)
    }
    activeCallbackId = null
    enterpriseState.loginBusy = false
  }
}

export async function cancelEnterpriseLogin(): Promise<void> {
  const id = activeCallbackId
  if (!id) return
  activeCallbackId = null
  await invoke('oauth_callback_cancel', { id }).catch(() => undefined)
  enterpriseState.error = '登录已取消。'
}

export async function logoutEnterprise(): Promise<void> {
  if (session) await session.forgetRefreshToken()
  session?.clear()
  enterpriseState.loggedIn = false
  enterpriseState.error = ''
}

/** Called when an authenticated request still returns 401 after a refresh attempt. */
export function markEnterpriseSessionExpired(): void {
  if (enterpriseState.mode !== 'enterprise') return
  session?.clear()
  enterpriseState.loggedIn = false
  enterpriseState.error = '登录已过期，请重新登录。'
}

/**
 * Persists the new launcher mode (Rust stops / starts the sidecar accordingly). The caller reloads
 * the webview afterwards so every module starts with the right resolver.
 */
export async function switchAppMode(mode: AppMode, serverUrl?: string): Promise<void> {
  if (!isTauri) throw new Error('运行模式切换仅在桌面应用中可用。')
  let normalized = ''
  if (mode === 'enterprise') {
    normalized = normalizeServerUrl(serverUrl ?? '')
  } else if (enterpriseState.mode === 'enterprise' && enterpriseState.serverUrl) {
    // Leaving enterprise mode: remove the stored refresh token for the old server.
    await tauriSecretStore.delete(refreshSecretKey(enterpriseState.serverUrl)).catch(() => undefined)
  }
  await invoke('set_app_mode', { mode, serverUrl: normalized })
}
