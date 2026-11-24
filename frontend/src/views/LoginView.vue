<template>
  <AuthShell title="欢迎回来" subtitle="登录后继续管理数据源、度量值与报告模板。">
    <v-form @submit.prevent="onSubmit">
      <v-text-field
        v-model="email"
        label="邮箱地址"
        type="email"
        prepend-inner-icon="mdi-email-outline"
        autocomplete="username"
        required
        class="mb-3"
      />
      <v-text-field
        v-model="password"
        label="密码"
        :type="showPassword ? 'text' : 'password'"
        prepend-inner-icon="mdi-lock-outline"
        :append-inner-icon="showPassword ? 'mdi-eye-off-outline' : 'mdi-eye-outline'"
        autocomplete="current-password"
        required
        minlength="6"
        class="mb-4"
        @click:append-inner="showPassword = !showPassword"
      />
      <v-alert v-if="error" type="error" variant="tonal" density="compact" class="mb-4">{{ error }}</v-alert>
      <v-btn type="submit" color="primary" size="large" block class="auth-submit" :loading="loading">登录</v-btn>
    </v-form>

    <div class="auth-switch">
      还没有账号？
      <router-link to="/register">立即注册</router-link>
    </div>
    <div class="auth-footer-note">遇到问题请联系平台管理员 · 微信：aotian0398 · QQ：284207417</div>
  </AuthShell>
</template>

<script setup lang="ts">
import { ref } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import AuthShell from '../components/AuthShell.vue'
import { useAuthStore } from '../stores/auth'

const route = useRoute()
const router = useRouter()
const auth = useAuthStore()
const email = ref('')
const password = ref('')
const error = ref('')
const loading = ref(false)
const showPassword = ref(false)

function targetAfterAuth() {
  const redirect = route.query.redirect
  return typeof redirect === 'string' && redirect.startsWith('/') ? redirect : '/'
}

async function onSubmit() {
  error.value = ''
  loading.value = true
  try {
    await auth.login(email.value, password.value)
    router.push(targetAfterAuth())
  } catch (e: any) {
    error.value = e?.message || '登录失败'
  } finally {
    loading.value = false
  }
}
</script>
