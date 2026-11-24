import { defineStore } from 'pinia'
import { apiFetch } from '../lib/api'

export type TenantInfo = {
  id: string
  name: string
  role?: string
}

export type AuthUser = {
  authenticated: boolean
  email?: string
  role?: string
  defaultTenantId?: string | null
  tenant?: TenantInfo | null
  tenants?: TenantInfo[]
}

// Concurrent callers (router guard + App mount) share one /api/auth/me request.
let meRequest: Promise<void> | null = null

export const useAuthStore = defineStore('auth', {
  state: () => ({
    user: null as AuthUser | null,
    loading: false,
  }),
  getters: {
    isAuthenticated: (s) => !!s.user?.authenticated,
    isPlatformAdmin: (s) => s.user?.role === 'PlatformAdmin',
    tenants: (s) => s.user?.tenants || [],
    activeTenant: (s) => s.user?.tenant || null,
    canManageTenant: (s) =>
      s.user?.role === 'PlatformAdmin' || s.user?.tenant?.role === 'Owner',
  },
  actions: {
    /** Loads /api/auth/me once; pass force to refresh after login. */
    fetchMe(force = false) {
      if (!force && this.user !== null) return Promise.resolve()
      if (meRequest) return meRequest

      this.loading = true
      meRequest = (async () => {
        try {
          this.user = await apiFetch<AuthUser>('/api/auth/me')
        } catch {
          this.user = { authenticated: false }
        } finally {
          this.loading = false
          meRequest = null
        }
      })()
      return meRequest
    },
    async login(email: string, password: string) {
      await apiFetch('/api/auth/login', {
        method: 'POST',
        body: JSON.stringify({ email, password }),
      })
      await this.fetchMe(true)
    },
    async switchTenant(tenantId: string) {
      await apiFetch('/api/auth/switch-tenant', {
        method: 'POST',
        body: JSON.stringify({ tenantId }),
      })
      // Reload so every view drops the previous tenant's cached data.
      window.location.reload()
    },
    async register(email: string, password: string) {
      await apiFetch('/api/auth/register', {
        method: 'POST',
        body: JSON.stringify({ email, password }),
      })
      await this.fetchMe(true)
    },
    async logout() {
      try {
        await apiFetch('/api/auth/logout', { method: 'POST' })
      } finally {
        this.user = { authenticated: false }
      }
    },
  },
})
