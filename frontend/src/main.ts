import { createApp } from 'vue'
import { createPinia } from 'pinia'
import App from './App.vue'
import router from './router'

import 'vuetify/styles'
import '@mdi/font/css/materialdesignicons.css'
import './styles/main.css'
import './styles/glass.css'
import { createVuetify } from 'vuetify'
import * as components from 'vuetify/components'
import * as directives from 'vuetify/directives'
import { en, zhHans } from 'vuetify/locale'
import { applyCssTheme, loadStoredMode, loadStoredPrimary, makeTheme, systemPrefersDark } from './lib/theme'
import { installI18n, localeMeta } from './i18n'

const initialMode = loadStoredMode()
const initialDark = initialMode === 'dark' || (initialMode === 'system' && systemPrefersDark())
const initialPrimary = loadStoredPrimary()
applyCssTheme(initialPrimary, initialDark)

const initialLocale = localeMeta()

const vuetify = createVuetify({
  components,
  directives,
  locale: {
    locale: initialLocale.vuetify || 'en',
    fallback: 'en',
    messages: { en, zhHans },
  },
  theme: {
    defaultTheme: initialDark ? 'dark' : 'light',
    themes: {
      light: makeTheme(initialPrimary, false),
      dark: makeTheme(initialPrimary, true),
    },
  },
  defaults: {
    VCard: {
      elevation: 0,
      rounded: 'md',
    },
    VBtn: {
      rounded: 'sm',
      elevation: 0,
    },
    VTextField: {
      variant: 'outlined',
      density: 'compact',
      color: 'primary',
    },
    VSelect: {
      variant: 'outlined',
      density: 'compact',
      color: 'primary',
    },
    VTextarea: {
      variant: 'outlined',
      density: 'compact',
      color: 'primary',
    },
    VAutocomplete: {
      variant: 'outlined',
      density: 'compact',
      color: 'primary',
    },
    VCombobox: {
      variant: 'outlined',
      density: 'compact',
      color: 'primary',
    },
    VFileInput: {
      variant: 'outlined',
      density: 'compact',
      color: 'primary',
    },
    VTable: {
      density: 'comfortable',
    },
    VChip: {
      rounded: 'sm',
    },
    VProgressLinear: {
      rounded: true,
      color: 'primary',
    },
  },
})

const app = createApp(App)
installI18n(app)
app.use(createPinia()).use(router).use(vuetify).mount('#app')
