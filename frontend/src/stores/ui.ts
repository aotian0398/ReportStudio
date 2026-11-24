import { defineStore } from 'pinia'
import {
  DEFAULT_MODE,
  DEFAULT_PRIMARY,
  MODE_STORAGE_KEY,
  PRIMARY_STORAGE_KEY,
  loadStoredMode,
  loadStoredPrimary,
  normalizeHex,
  systemPrefersDark,
  type ThemeMode,
} from '../lib/theme'

export const useUiStore = defineStore('ui', {
  state: () => ({
    mode: loadStoredMode() as ThemeMode,
    primary: loadStoredPrimary(),
    systemDark: systemPrefersDark(),
    themeDrawer: false,
  }),
  getters: {
    isDark: (state) => state.mode === 'dark' || (state.mode === 'system' && state.systemDark),
    isSystem: (state) => state.mode === 'system',
  },
  actions: {
    setMode(mode: ThemeMode) {
      this.mode = mode
      try {
        localStorage.setItem(MODE_STORAGE_KEY, mode)
      } catch {
        /* storage may be unavailable */
      }
    },
    setPrimary(value: string) {
      this.primary = normalizeHex(value)
      try {
        localStorage.setItem(PRIMARY_STORAGE_KEY, this.primary)
      } catch {
        /* storage may be unavailable */
      }
    },
    setSystemDark(value: boolean) {
      this.systemDark = value
    },
    toggleDark() {
      this.setMode(this.isDark ? 'light' : 'dark')
    },
    reset() {
      this.setMode(DEFAULT_MODE)
      this.setPrimary(DEFAULT_PRIMARY)
    },
  },
})
