import type { LocaleModule } from '../index'

/// Chinese is the source language: keys are the Chinese strings themselves, so an empty
/// messages map simply returns each key unchanged (with `{name}` interpolation applied).
const locale: LocaleModule = {
  meta: {
    code: 'zh-CN',
    name: '简体中文',
    englishName: 'Simplified Chinese',
    shortLabel: '中',
    htmlLang: 'zh-CN',
    vuetify: 'zhHans',
    order: 0,
  },
  messages: {},
}

export default locale
