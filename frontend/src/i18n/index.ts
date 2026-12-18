import { computed, ref, type App } from 'vue'

export type LocaleMeta = {
  /** BCP 47 code, also used as the file name (locales/<code>.ts) and localStorage value. */
  code: string
  /** Native display name. */
  name: string
  /** English display name. */
  englishName: string
  /** Compact button label. */
  shortLabel: string
  /** Value for <html lang="...">. */
  htmlLang: string
  /** Vuetify built-in locale key (e.g. zhHans / en). */
  vuetify?: string
  /** Lower numbers come first in the language menu. */
  order?: number
}

export type LocaleMessages = Record<string, string>

export type LocaleModule = {
  meta: LocaleMeta
  messages: LocaleMessages
}

/// Every file under locales/*.ts is discovered automatically. To add a language, drop a new
/// file in that folder (with meta + messages) and it appears in every switcher; keys are the
/// Chinese source strings so untranslated entries gracefully fall back to Chinese.
const modules = import.meta.glob<LocaleModule>('./locales/*.ts', {
  eager: true,
  import: 'default',
})

const registry = new Map<string, LocaleModule>()
for (const entry of Object.values(modules)) {
  if (entry?.meta?.code && entry.messages) registry.set(entry.meta.code, entry)
}

export const DEFAULT_LOCALE = 'zh-CN'
const LOCALE_STORAGE_KEY = 'rs-ui-locale'

function normalize(raw: string) {
  return raw.trim().toLowerCase().replace('_', '-')
}

export function resolveLocale(raw: string | null | undefined): string {
  const value = normalize(String(raw || ''))
  if (!value) return DEFAULT_LOCALE
  const exact = Array.from(registry.keys()).find((code) => normalize(code) === value)
  if (exact) return exact
  const base = value.split('-')[0]
  const byBase = Array.from(registry.keys()).find((code) => normalize(code).split('-')[0] === base)
  return byBase || DEFAULT_LOCALE
}

function readStoredLocale() {
  try {
    return resolveLocale(localStorage.getItem(LOCALE_STORAGE_KEY))
  } catch {
    return DEFAULT_LOCALE
  }
}

export const locale = ref(readStoredLocale())

export const availableLocales = computed<LocaleMeta[]>(() =>
  Array.from(registry.values())
    .map((entry) => entry.meta)
    .sort((a, b) => (a.order ?? 100) - (b.order ?? 100) || a.code.localeCompare(b.code)),
)

export function localeMeta(code = locale.value): LocaleMeta {
  return (
    registry.get(resolveLocale(code))?.meta || {
      code: DEFAULT_LOCALE,
      name: '简体中文',
      englishName: 'Simplified Chinese',
      shortLabel: '中',
      htmlLang: 'zh-CN',
    }
  )
}

function applyDocumentLocale(code: string) {
  if (typeof document === 'undefined') return
  const meta = localeMeta(code)
  document.documentElement.lang = meta.htmlLang || meta.code
}

applyDocumentLocale(locale.value)

/// Look up a translation by its Chinese source key, with `{name}` interpolation. Missing entries
/// fall back to the default locale and finally to the key itself.
export function t(key: string, params?: Record<string, string | number>): string {
  const active = locale.value
  let text = registry.get(active)?.messages[key]
  if (text == null) text = registry.get(DEFAULT_LOCALE)?.messages[key]
  if (text == null) text = key
  if (params) {
    text = text.replace(/\{(\w+)\}/g, (whole, name: string) =>
      params[name] !== undefined && params[name] !== null ? String(params[name]) : whole,
    )
  }
  return text
}

export function setLocale(raw: string) {
  const next = resolveLocale(raw)
  if (next === locale.value) {
    applyDocumentLocale(next)
    return
  }
  locale.value = next
  try {
    localStorage.setItem(LOCALE_STORAGE_KEY, next)
  } catch {
    /* storage may be unavailable */
  }
  applyDocumentLocale(next)
}

export function useI18n() {
  return {
    t,
    locale,
    setLocale,
    availableLocales,
    localeMeta,
  }
}

export function installI18n(app: App) {
  app.config.globalProperties.$t = t
  app.provide('i18n', { t, locale, setLocale, availableLocales, localeMeta })
}

declare module 'vue' {
  interface ComponentCustomProperties {
    $t: typeof t
  }
}
