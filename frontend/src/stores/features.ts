import { defineStore } from 'pinia'
import { apiFetch } from '../lib/api'

export type FeatureFlagState = {
  key: string
  name: string
  description: string
  enabled: boolean
  defaultEnabled: boolean
  expired: boolean
  owner: string
  createdAt: string
  expiresAt?: string | null
  cleanup: string
  updatedAt?: string | null
  updatedBy?: string | null
}

type FeaturesResponse = {
  flags: Record<string, boolean>
  definitions: FeatureFlagState[]
}

export const useFeatureStore = defineStore('features', {
  state: () => ({
    flags: {} as Record<string, boolean>,
    definitions: [] as FeatureFlagState[],
    loaded: false,
  }),
  getters: {
    /** Evaluated flag value from the server; falls back when the endpoint is unavailable. */
    isEnabled: (s) => (key: string, fallback = false) => s.flags[key] ?? fallback,
    isExpired: (s) => (key: string) => !!s.definitions.find((item) => item.key === key)?.expired,
  },
  actions: {
    async fetch(force = false) {
      if (this.loaded && !force) return
      try {
        const res = await apiFetch<FeaturesResponse>('/api/features')
        this.flags = res?.flags || {}
        this.definitions = res?.definitions || []
      } catch {
        // Keep the per-call fallbacks when the endpoint cannot be reached.
      } finally {
        this.loaded = true
      }
    },
  },
})
