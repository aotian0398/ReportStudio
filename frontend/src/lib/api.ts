import { locale, t } from '../i18n'
import type { components } from './api-types'

/** DTO schemas generated from docs/openapi.json (`yarn api:types`). */
export type ApiSchemas = components['schemas']

export async function apiFetch<T = any>(url: string, options: RequestInit = {}): Promise<T> {
  const res = await fetch(url, {
    credentials: 'include',
    ...options,
    headers: {
      ...(options.headers || {}),
      'Content-Type': 'application/json',
      'Accept-Language': locale.value,
    },
  })
  const text = await res.text()
  let data: any = null
  try {
    data = text ? JSON.parse(text) : null
  } catch {
    data = text
  }
  if (!res.ok) {
    const msg = (data && (data.error || data.message)) || t('请求失败: {status}', { status: res.status })
    // A removed member or expired cookie: send the user back to the login page once.
    if (res.status === 401 && !url.startsWith('/api/auth/login') && !url.startsWith('/api/auth/me')) {
      const here = window.location.pathname + window.location.search
      if (!window.location.pathname.startsWith('/login')) {
        window.location.assign(`/login?redirect=${encodeURIComponent(here)}`)
      }
    }
    throw new Error(msg)
  }
  return data as T
}
