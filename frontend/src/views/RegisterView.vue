<template>
  <AuthShell :title="t('创建平台账号')" :subtitle="t('注册后将为你创建一个独立的工作空间（租户），数据与其它客户完全隔离。')">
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
        :label="t('密码（至少 6 位）')"
        :type="showPassword ? 'text' : 'password'"
        prepend-inner-icon="mdi-lock-outline"
        :append-inner-icon="showPassword ? 'mdi-eye-off-outline' : 'mdi-eye-outline'"
        autocomplete="new-password"
        required
        minlength="6"
        class="mb-3"
        @click:append-inner="showPassword = !showPassword"
      />
      <v-text-field
        v-model="confirmPassword"
        :label="t('确认密码')"
        :type="showPassword ? 'text' : 'password'"
        prepend-inner-icon="mdi-lock-check-outline"
        autocomplete="new-password"
        required
        minlength="6"
        class="mb-4"
      />
      <v-alert v-if="error" type="error" variant="tonal" density="compact" class="mb-4">{{ error }}</v-alert>
      <v-btn type="submit" color="primary" size="large" block class="auth-submit" :loading="loading">{{ t('注册') }}</v-btn>
    </v-form>

    <div class="auth-switch">
      {{ t('已有账号？') }}
      <router-link to="/login">{{ t('去登录') }}</router-link>
    </div>
    <div class="auth-footer-note">{{ t('注册即表示同意平台的使用规范 · ReportStudio') }}</div>
  </AuthShell>
</template>

<script setup lang="ts">
import { ref } from 'vue'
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
const confirmPassword = ref('')
const error = ref('')
const loading = ref(false)
const showPassword = ref(false)

function targetAfterAuth() {
  const redirect = route.query.redirect
  return typeof redirect === 'string' && redirect.startsWith('/') ? redirect : '/'
}

async function onSubmit() {
  error.value = ''
  if (password.value !== confirmPassword.value) {
    error.value = t('两次输入的密码不一致')
    return
  }
  loading.value = true
  try {
    await auth.register(email.value, password.value)
    router.push(targetAfterAuth())
  } catch (e: any) {
    error.value = e?.message || t('注册失败')
  } finally {
    loading.value = false
  }
}
</script>
