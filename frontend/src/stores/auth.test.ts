import { beforeEach, describe, expect, it } from 'vitest'
import { createPinia, setActivePinia } from 'pinia'
import { useAuthStore } from './auth'

describe('auth store capabilities', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
  })

  it('grants nothing when logged out', () => {
    const auth = useAuthStore()
    expect(auth.isAuthenticated).toBe(false)
    expect(auth.canManageTenant).toBe(false)
    expect(auth.canManageDatasources).toBe(false)
  })

  it('prefers the capabilities computed by the server', () => {
    const auth = useAuthStore()
    auth.user = {
      authenticated: true,
      role: 'Member',
      tenant: { id: 't1', name: 'Acme', role: 'Member' },
      capabilities: { manageTenant: true, manageDatasources: true },
    }
    expect(auth.canManageTenant).toBe(true)
    expect(auth.canManageDatasources).toBe(true)
  })

  it('honours an explicit server deny even for an Owner role string', () => {
    const auth = useAuthStore()
    auth.user = {
      authenticated: true,
      tenant: { id: 't1', name: 'Acme', role: 'Owner' },
      capabilities: { manageTenant: true, manageDatasources: false },
    }
    expect(auth.canManageTenant).toBe(true)
    expect(auth.canManageDatasources).toBe(false)
  })

  it('falls back to role rules for servers that do not report capabilities', () => {
    const auth = useAuthStore()
    auth.user = {
      authenticated: true,
      tenant: { id: 't1', name: 'Acme', role: 'Member' },
    }
    expect(auth.canManageTenant).toBe(false)
    expect(auth.canManageDatasources).toBe(false)

    auth.user = {
      authenticated: true,
      tenant: { id: 't1', name: 'Acme', role: 'Owner' },
    }
    expect(auth.canManageTenant).toBe(true)
    expect(auth.canManageDatasources).toBe(true)

    auth.user = { authenticated: true, role: 'PlatformAdmin' }
    expect(auth.canManageTenant).toBe(true)
    expect(auth.canManageDatasources).toBe(true)
  })

  it('exposes project scopes reported for a restricted member', () => {
    const auth = useAuthStore()
    auth.user = { authenticated: true }
    expect(auth.projectRestricted).toBe(false)
    expect(auth.projectScopes).toEqual([])

    auth.user = {
      authenticated: true,
      projectRestricted: true,
      scopes: [{ project: '项目A', folders: ['财务'] }],
    }
    expect(auth.projectRestricted).toBe(true)
    expect(auth.projectScopes).toEqual([{ project: '项目A', folders: ['财务'] }])
  })
})
