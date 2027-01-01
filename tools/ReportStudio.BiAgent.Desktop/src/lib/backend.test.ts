import { afterEach, describe, expect, it, vi } from 'vitest'
import {
  authorizedFetch,
  fromBackendInfo,
  resolveBackendConnection,
  resolveBackendPath,
  setBackendResolver,
  staticTokenProvider,
  type BackendConnection,
} from './backend'

function jsonResponse(status: number, body = '{}'): Response {
  return new Response(body, { status, headers: { 'Content-Type': 'application/json' } })
}

function connection(overrides: Partial<BackendConnection> = {}): BackendConnection {
  return {
    baseUrl: 'https://bi.example.com',
    info: { baseUrl: 'https://bi.example.com', token: '', workspace: '', port: 0 },
    token: staticTokenProvider('token-1'),
    ...overrides,
  }
}

afterEach(() => {
  vi.unstubAllGlobals()
  setBackendResolver(null)
})

describe('backend connection', () => {
  it('normalizes the base URL and keeps static token info', async () => {
    const local = fromBackendInfo({ baseUrl: 'http://127.0.0.1:5000/', token: 'sidecar-token', workspace: 'C:/ws', port: 5000 })
    expect(local.baseUrl).toBe('http://127.0.0.1:5000')
    expect(local.info.baseUrl).toBe('http://127.0.0.1:5000')
    expect(local.info.workspace).toBe('C:/ws')
    expect(await local.token()).toBe('sidecar-token')
  })

  it('caches the resolver result and can be switched to another resolver', async () => {
    const first = connection()
    const firstResolver = vi.fn(async () => first)
    setBackendResolver(firstResolver)
    expect(await resolveBackendConnection()).toBe(first)
    expect(await resolveBackendConnection()).toBe(first)
    expect(firstResolver).toHaveBeenCalledTimes(1)

    const second = connection({ baseUrl: 'https://other.example.com' })
    const secondResolver = vi.fn(async () => second)
    setBackendResolver(secondResolver)
    expect(await resolveBackendConnection()).toBe(second)
    expect(secondResolver).toHaveBeenCalledTimes(1)
  })

  it('does not cache a failed resolver attempt', async () => {
    let attempts = 0
    setBackendResolver(async () => {
      attempts++
      if (attempts === 1) throw new Error('not logged in')
      return connection()
    })
    await expect(resolveBackendConnection()).rejects.toThrow('not logged in')
    const resolved = await resolveBackendConnection()
    expect(resolved.baseUrl).toBe('https://bi.example.com')
    expect(attempts).toBe(2)
  })
})

describe('authorizedFetch', () => {
  it('attaches the bearer token and retries once after a 401 refresh', async () => {
    const refreshToken = vi.fn(async () => 'fresh-token')
    const fetchMock = vi
      .fn()
      .mockResolvedValueOnce(jsonResponse(401, '{"error":"expired"}'))
      .mockResolvedValueOnce(jsonResponse(200, '{"ok":true}'))
    vi.stubGlobal('fetch', fetchMock)

    const response = await authorizedFetch(connection({ refreshToken }), '/api/runs', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: '{}',
    })

    expect(response.status).toBe(200)
    expect(refreshToken).toHaveBeenCalledTimes(1)
    expect(fetchMock).toHaveBeenCalledTimes(2)
    expect(fetchMock.mock.calls[0][0]).toBe('https://bi.example.com/api/runs')
    expect(new Headers(fetchMock.mock.calls[0][1].headers).get('Authorization')).toBe('Bearer token-1')
    expect(new Headers(fetchMock.mock.calls[0][1].headers).get('Content-Type')).toBe('application/json')
    expect(new Headers(fetchMock.mock.calls[1][1].headers).get('Authorization')).toBe('Bearer fresh-token')
    expect(fetchMock.mock.calls[1][1].method).toBe('POST')
    expect(fetchMock.mock.calls[1][1].body).toBe('{}')
  })

  it('returns the 401 response when the refresh fails or is unavailable', async () => {
    const fetchMock = vi.fn().mockResolvedValue(jsonResponse(401, '{"error":"unauthorized"}'))
    vi.stubGlobal('fetch', fetchMock)

    const withoutRefresh = await authorizedFetch(connection(), '/api/health')
    expect(withoutRefresh.status).toBe(401)
    expect(fetchMock).toHaveBeenCalledTimes(1)

    const refreshToken = vi.fn(async () => null)
    const withFailedRefresh = await authorizedFetch(connection({ refreshToken }), '/api/health')
    expect(withFailedRefresh.status).toBe(401)
    expect(refreshToken).toHaveBeenCalledTimes(1)
    expect(fetchMock).toHaveBeenCalledTimes(2)
  })

  it('prefixes /api paths with a configured enterprise API prefix but leaves OAuth and absolute URLs alone', () => {
    const enterprise = connection({ apiPrefix: '/api/biagent' })
    expect(resolveBackendPath(enterprise, '/api/settings')).toBe('https://bi.example.com/api/biagent/settings')
    expect(resolveBackendPath(enterprise, '/api/runs/r1/events')).toBe('https://bi.example.com/api/biagent/runs/r1/events')
    expect(resolveBackendPath(enterprise, '/oauth/token')).toBe('https://bi.example.com/oauth/token')
    expect(resolveBackendPath(enterprise, 'https://signed.example.com/report.docx')).toBe('https://signed.example.com/report.docx')
    // Local mode has no prefix: requests stay under /api.
    expect(resolveBackendPath(connection(), '/api/settings')).toBe('https://bi.example.com/api/settings')
  })

  it('uses an absolute URL as-is', async () => {
    const fetchMock = vi.fn().mockResolvedValue(jsonResponse(200))
    vi.stubGlobal('fetch', fetchMock)
    await authorizedFetch(connection(), 'https://signed.example.com/report.docx?sig=abc')
    expect(fetchMock.mock.calls[0][0]).toBe('https://signed.example.com/report.docx?sig=abc')
    expect(new Headers(fetchMock.mock.calls[0][1].headers).get('Authorization')).toBe('Bearer token-1')
  })
})
