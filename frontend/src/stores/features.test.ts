import { beforeEach, describe, expect, it } from 'vitest'
import { createPinia, setActivePinia } from 'pinia'
import { useFeatureStore } from './features'

describe('feature flag store', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
  })

  it('evaluates server flags and keeps false overrides', () => {
    const features = useFeatureStore()
    features.flags = { 'ui.datasource-batch-match': false, 'notify.webhooks': true }

    expect(features.isEnabled('ui.datasource-batch-match', true)).toBe(false)
    expect(features.isEnabled('notify.webhooks', false)).toBe(true)
    // Unknown flags fall back to the caller's default.
    expect(features.isEnabled('unknown.flag', true)).toBe(true)
    expect(features.isEnabled('unknown.flag')).toBe(false)
  })

  it('reports expired flags from the lifecycle metadata', () => {
    const features = useFeatureStore()
    features.definitions = [
      {
        key: 'old.flag',
        name: 'Old',
        description: '',
        enabled: false,
        defaultEnabled: false,
        expired: true,
        owner: 'platform',
        createdAt: '2026-01-01T00:00:00Z',
        expiresAt: '2026-06-01T00:00:00Z',
        cleanup: 'remove',
      },
    ]
    expect(features.isExpired('old.flag')).toBe(true)
    expect(features.isExpired('missing.flag')).toBe(false)
  })
})
