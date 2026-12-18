import type { LocaleModule } from '../index'
import messages from './en-US.json'

const locale: LocaleModule = {
  meta: {
    code: 'en-US',
    name: 'English',
    englishName: 'English',
    shortLabel: 'EN',
    htmlLang: 'en',
    vuetify: 'en',
    order: 1,
  },
  messages,
}

export default locale
