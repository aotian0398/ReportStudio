import { createHash } from 'node:crypto'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { authorizedFetch } from './backend'
import {
  EnterpriseLoginRequiredError,
  EnterpriseSession,
  buildAuthorizeUrl,
  createPkcePair,
  normalizeServerUrl,
  parseTokenPayload,
  refreshSecretKey,
  type SecretStore,
} from './enterprise'

class MemorySecrets implements SecretStore {
  readonly values = new Map<string, string>()

  async get(key: string): Promise<string | null> {
    return this.values.get(key) ?? null
  }

  async set(key: string, value: string): Promise<void> {
    this.values.set(key, value)
  }

  async delete(key: string): Promise<void> {
    this.values.delete(key)
  }
}

function jsonResponse(status: number, body: unknown): Response {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
}

afterEach(() => {
  vi.unstubAllGlobals()
})

describe('enterprise server URL', () => {
  it('accepts https URLs and loopback http, strips trailing slashes', () => {
    expect(normalizeServerUrl(' https://bi.example.com/ ')).toBe('https://bi.example.com')
    expect(normalizeServerUrl('https://bi.example.com/reportstudio/')).toBe('https://bi.example.com/reportstudio')
    expect(normalizeServerUrl('https://bi.example.com:8443')).toBe('https://bi.example.com:8443')
    expect(normalizeServerUrl('http://127.0.0.1:8080/')).toBe('http://127.0.0.1:8080')
    expect(normalizeServerUrl('http://localhost:8080')).toBe('http://localhost:8080')
    expect(normalizeServerUrl('http://[::1]:8080')).toBe('http://[::1]:8080')
  })

  it('rejects empty, non-http, remote http, credentials and query strings', () => {
    expect(() => normalizeServerUrl('')).toThrow(/请填写/)
    expect(() => normalizeServerUrl('ftp://bi.example.com')).toThrow(/https/)
    expect(() => normalizeServerUrl('not a url')).toThrow(/合法/)
    expect(() => normalizeServerUrl('http://bi.example.com')).toThrow(/https/)
    expect(() => normalizeServerUrl('http://192.168.1.10:8080')).toThrow(/https/)
    expect(() => normalizeServerUrl('https://user:pass@bi.example.com')).toThrow(/用户名或密码/)
    expect(() => normalizeServerUrl('https://bi.example.com/?a=1')).toThrow(/查询参数/)
    expect(() => normalizeServerUrl('https://bi.example.com/#x')).toThrow(/锚点/)
  })

  it('derives the credential manager key from the normalized server URL', () => {
    expect(refreshSecretKey('https://bi.example.com/')).toBe('enterprise:refresh_token:https://bi.example.com')
  })
})

describe('PKCE authorization request', () => {
  it('creates a verifier and matching S256 challenge', async () => {
    const pair = await createPkcePair()
    expect(pair.verifier).toMatch(/^[A-Za-z0-9_-]{64}$/)
    expect(pair.challenge).toMatch(/^[A-Za-z0-9_-]{43}$/)
    const expected = createHash('sha256').update(pair.verifier).digest('base64url')
    expect(pair.challenge).toBe(expected)

    const other = await createPkcePair()
    expect(other.verifier).not.toBe(pair.verifier)
  })

  it('builds the authorize URL with code_challenge_method S256 and encoded parameters', () => {
    const url = new URL(
      buildAuthorizeUrl(
        'https://bi.example.com/',
        'http://127.0.0.1:43210/callback',
        'state-123',
        'challenge_abc',
      ),
    )
    expect(url.origin + url.pathname).toBe('https://bi.example.com/oauth/authorize')
    expect(url.searchParams.get('response_type')).toBe('code')
    expect(url.searchParams.get('client_id')).toBe('reportstudio-desktop')
    expect(url.searchParams.get('redirect_uri')).toBe('http://127.0.0.1:43210/callback')
    expect(url.searchParams.get('state')).toBe('state-123')
    expect(url.searchParams.get('code_challenge')).toBe('challenge_abc')
    expect(url.searchParams.get('code_challenge_method')).toBe('S256')
    expect(url.searchParams.get('scope')).toBe('openid profile')
  })
})

describe('token payload parsing', () => {
  it('parses snake_case tokens, defaults expires_in and accepts camelCase', () => {
    const tokens = parseTokenPayload(
      { access_token: 'a1', refresh_token: 'r1', expires_in: 120, token_type: 'Bearer' },
      1_000,
    )
    expect(tokens).toEqual({ accessToken: 'a1', refreshToken: 'r1', expiresAt: 1_000 + 120_000 })

    const camel = parseTokenPayload({ accessToken: 'a2', refreshToken: 'r2' }, 5_000)
    expect(camel).toEqual({ accessToken: 'a2', refreshToken: 'r2', expiresAt: 5_000 + 3_600_000 })
    expect(camel.refreshToken).toBe('r2')
  })

  it('reports OAuth error details when access_token is missing', () => {
    expect(() => parseTokenPayload({})).toThrow(/缺少 access_token/)
    expect(() => parseTokenPayload({ error: 'invalid_grant', error_description: '授权码已过期' })).toThrow(/授权码已过期/)
  })
})

describe('EnterpriseSession', () => {
  const server = 'https://bi.example.com'

  it('exchanges the authorization code, stores the refresh token and sets the access token', async () => {
    const secrets = new MemorySecrets()
    const bodies: URLSearchParams[] = []
    const fetchMock = vi.fn(async (_input: RequestInfo | URL, init?: RequestInit) => {
      bodies.push(new URLSearchParams(String(init?.body)))
      return jsonResponse(200, { access_token: 'acc-1', refresh_token: 'ref-1', expires_in: 900 })
    })
    vi.stubGlobal('fetch', fetchMock)

    const session = new EnterpriseSession(`${server}/`, secrets)
    const tokens = await session.exchangeAuthorizationCode('code-1', 'verifier-1', 'http://127.0.0.1:9/callback')

    expect(tokens.accessToken).toBe('acc-1')
    expect(String(fetchMock.mock.calls[0][0])).toBe(`${server}/oauth/token`)
    expect(bodies[0].get('grant_type')).toBe('authorization_code')
    expect(bodies[0].get('code')).toBe('code-1')
    expect(bodies[0].get('code_verifier')).toBe('verifier-1')
    expect(bodies[0].get('redirect_uri')).toBe('http://127.0.0.1:9/callback')
    expect(bodies[0].get('client_id')).toBe('reportstudio-desktop')
    expect(secrets.values.get(refreshSecretKey(server))).toBe('ref-1')
    expect(await session.ensureAccessToken()).toBe('acc-1')
    expect(session.connection().apiPrefix).toBe('/api/biagent')
    expect(session.connection().baseUrl).toBe(server)
  })

  it('silently refreshes from the credential store, rotates the refresh token and retries a 401', async () => {
    const secrets = new MemorySecrets()
    await secrets.set(refreshSecretKey(server), 'ref-1')
    const session = new EnterpriseSession(server, secrets)
    // Simulate a stale access token that the server still rejects with 401.
    session.setTokens({ accessToken: 'stale', refreshToken: null, expiresAt: Date.now() + 3_600_000 })

    const tokenBodies: URLSearchParams[] = []
    const fetchMock = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input)
      if (url === `${server}/oauth/token`) {
        tokenBodies.push(new URLSearchParams(String(init?.body)))
        return jsonResponse(200, { access_token: 'acc-fresh', refresh_token: 'ref-2', expires_in: 3600 })
      }
      const auth = new Headers(init?.headers).get('Authorization')
      if (auth === 'Bearer acc-fresh') return jsonResponse(200, { ok: true })
      return jsonResponse(401, { error: 'unauthorized' })
    })
    vi.stubGlobal('fetch', fetchMock)

    const response = await authorizedFetch(session.connection(), '/api/health')

    expect(response.status).toBe(200)
    expect(tokenBodies).toHaveLength(1)
    expect(tokenBodies[0].get('grant_type')).toBe('refresh_token')
    expect(tokenBodies[0].get('refresh_token')).toBe('ref-1')
    expect(secrets.values.get(refreshSecretKey(server))).toBe('ref-2')
    expect(await session.ensureAccessToken()).toBe('acc-fresh')
    // The fresh token is cached; no second refresh happens for subsequent requests.
    const second = await authorizedFetch(session.connection(), '/api/health')
    expect(second.status).toBe(200)
    expect(tokenBodies).toHaveLength(1)
  })

  it('drops the stored refresh token on invalid_grant and requires a new login', async () => {
    const secrets = new MemorySecrets()
    await secrets.set(refreshSecretKey(server), 'ref-expired')
    const session = new EnterpriseSession(server, secrets)
    vi.stubGlobal(
      'fetch',
      vi.fn(async () => jsonResponse(400, { error: 'invalid_grant', error_description: 'refresh token expired' })),
    )

    await expect(session.ensureAccessToken()).rejects.toBeInstanceOf(EnterpriseLoginRequiredError)
    expect(secrets.values.has(refreshSecretKey(server))).toBe(false)
    expect(await session.restore()).toBe(false)
  })

  it('requires login when no refresh token is stored', async () => {
    const session = new EnterpriseSession(server, new MemorySecrets())
    await expect(session.ensureAccessToken()).rejects.toBeInstanceOf(EnterpriseLoginRequiredError)
  })
})
