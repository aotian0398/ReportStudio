import 'vuetify/styles'
import '@mdi/font/css/materialdesignicons.css'
import './styles.css'
import { createApp } from 'vue'
import { createVuetify } from 'vuetify'
import * as components from 'vuetify/components'
import * as directives from 'vuetify/directives'
import App from './App.vue'
import { bootstrapBackend } from './lib/enterprise'
import router from './router'

const vuetify = createVuetify({
  components,
  directives,
  theme: {
    defaultTheme: 'light',
    themes: {
      light: {
        colors: {
          primary: '#0d9488',
          secondary: '#3b82f6',
          surface: '#ffffff',
          background: '#f1f5f9',
          error: '#dc2626',
          warning: '#d97706',
          success: '#059669',
        },
      },
    },
  },
  defaults: {
    VBtn: { rounded: 'lg' },
    VCard: { rounded: 'xl' },
    VTextField: { variant: 'outlined', density: 'comfortable', hideDetails: 'auto' },
    VTextarea: { variant: 'outlined', hideDetails: 'auto' },
    VSelect: { variant: 'outlined', density: 'comfortable', hideDetails: 'auto' },
    VChip: { rounded: 'lg' },
  },
})

// Decide local sidecar vs enterprise server (and silently restore an enterprise session)
// before the first view mounts, so every API call uses the right backend resolver.
void bootstrapBackend().finally(() => {
  createApp(App).use(router).use(vuetify).mount('#app')
})
