<template>
  <AuthShell :title="t('欢迎回来')" :subtitle="t('登录后继续管理数据源、度量值与报告模板。')">
    <v-form @submit.prevent="onSubmit">
      <v-text-field
        v-model="email"
        :label="t('邮箱地址')"
        type="email"
        prepend-inner-icon="mdi-email-outline"
        autocomplete="username"
        required
        class="mb-3"
      />
      <v-text-field
        v-model="password"
        :label="t('密码')"
        :type="showPassword ? 'text' : 'password'"
        prepend-inner-icon="mdi-lock-outline"
        :append-inner-icon="showPassword ? 'mdi-eye-off-outline' : 'mdi-eye-outline'"
        autocomplete="current-password"
        required
        minlength="6"
        class="mb-4"
        @click:append-inner="showPassword = !showPassword"
      />
      <div class="d-flex align-center ga-2 mb-3">
        <v-checkbox v-model="remember" :label="t('记住用户名和密码')" density="compact" hide-details color="primary" />
      </div>
      <div class="text-caption text-medium-emphasis mb-3">
        {{ t('密码只保存在本机浏览器里，公用电脑请勿勾选。') }}
      </div>
      <v-alert v-if="error" type="error" variant="tonal" density="compact" class="mb-4">{{ error }}</v-alert>
      <v-btn type="submit" color="primary" size="large" block class="auth-submit" :loading="loading">{{ t('登录') }}</v-btn>
    </v-form>

    <div class="auth-switch">
      {{ t('还没有账号？') }}
      <router-link to="/register">{{ t('立即注册') }}</router-link>
    </div>
    <div class="auth-footer-note">{{ t('遇到问题请联系平台管理员，微信：aotian0398，QQ：284207417') }}</div>
  </AuthShell>
</template>

<script setup lang="ts">
import { ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import AuthShell from '../components/AuthShell.vue'
import { useAuthStore } from '../stores/auth'
import { useI18n } from '../i18n'

const route = useRoute()
const router = useRouter()
const auth = useAuthStore()
const { t } = useI18n()
const email = ref('')
const password = ref('')
const error = ref('')
const loading = ref(false)
const showPassword = ref(false)
const remember = ref(false)

const REMEMBER_KEY = 'reportstudio.remember-login'

/// Credentials are lightly obfuscated before being written to localStorage so they do not sit
/// there in plain text. This is NOT encryption — the UI tells the user it stays on this machine.
function scramble(value: string): string {
  const text = encodeURIComponent(value)
  let out = ''
  for (let i = 0; i < text.length; i += 1) out += String.fromCharCode(text.charCodeAt(i) ^ 0x5a)
  return btoa(out)
}

function unscramble(value: string): string {
  try {
    const text = atob(value)
    let out = ''
    for (let i = 0; i < text.length; i += 1) out += String.fromCharCode(text.charCodeAt(i) ^ 0x5a)
    return decodeURIComponent(out)
  } catch {
    return ''
  }
}

function loadRemembered() {
  try {
    const raw = localStorage.getItem(REMEMBER_KEY)
    if (!raw) return
    const saved = JSON.parse(unscramble(raw)) as { email?: string; password?: string }
    if (saved?.email && saved?.password) {
      email.value = saved.email
      password.value = saved.password
      remember.value = true
    }
  } catch {
    localStorage.removeItem(REMEMBER_KEY)
  }
}

loadRemembered()

watch(remember, (value) => {
  if (!value) localStorage.removeItem(REMEMBER_KEY)
})

function targetAfterAuth() {
  const redirect = route.query.redirect
  return typeof redirect === 'string' && redirect.startsWith('/') ? redirect : '/'
}

async function onSubmit() {
  error.value = ''
  loading.value = true
  try {
    await auth.login(email.value, password.value)
    if (remember.value) {
      localStorage.setItem(
        REMEMBER_KEY,
        scramble(JSON.stringify({ email: email.value.trim(), password: password.value })),
      )
    } else {
      localStorage.removeItem(REMEMBER_KEY)
    }
    router.push(targetAfterAuth())
  } catch (e: any) {
    error.value = e?.message || t('登录失败')
  } finally {
    loading.value = false
  }
}
</script>
