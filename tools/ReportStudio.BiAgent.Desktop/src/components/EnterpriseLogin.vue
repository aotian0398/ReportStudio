<template>
  <div class="enterprise-login">
    <v-card variant="flat" border max-width="480" class="login-card">
      <v-card-text class="pa-8 d-flex flex-column ga-4">
        <div class="d-flex align-center ga-3">
          <div class="brand-logo">BI</div>
          <div>
            <div class="login-title">登录企业服务器</div>
            <div class="text-caption muted mono">{{ enterpriseState.serverUrl }}</div>
          </div>
        </div>
        <div class="text-body-2 muted login-desc">
          点击下方按钮后会在系统浏览器中打开企业登录页（OpenLDAP 账号）。完成登录后会自动返回本应用，无需手动复制授权码。
        </div>
        <v-alert v-if="enterpriseState.error" type="error" variant="tonal" density="compact">{{ enterpriseState.error }}</v-alert>
        <div class="d-flex align-center ga-3 flex-wrap">
          <v-btn color="primary" variant="flat" prepend-icon="mdi-login-variant" :loading="enterpriseState.loginBusy" @click="login">
            {{ enterpriseState.loginBusy ? '等待浏览器完成登录…' : '使用企业账号登录' }}
          </v-btn>
          <v-btn v-if="enterpriseState.loginBusy" variant="text" @click="cancel">取消登录</v-btn>
        </div>
        <v-divider />
        <div class="d-flex align-center justify-space-between ga-2 flex-wrap">
          <span class="text-caption muted">没有企业账号或服务器暂时不可用？</span>
          <v-btn size="small" variant="text" :disabled="enterpriseState.loginBusy" @click="switchToLocal">切换回本地工作区</v-btn>
        </div>
      </v-card-text>
    </v-card>
  </div>
</template>

<script setup lang="ts">
import {
  cancelEnterpriseLogin,
  enterpriseState,
  errorMessage,
  loginEnterprise,
  switchAppMode,
} from '../lib/enterprise'

const emit = defineEmits<{ (e: 'logged-in'): void }>()

async function login() {
  try {
    await loginEnterprise()
    emit('logged-in')
  } catch {
    // enterpriseState.error carries the message for the alert above
  }
}

async function cancel() {
  await cancelEnterpriseLogin()
}

async function switchToLocal() {
  if (enterpriseState.loginBusy) return
  if (!window.confirm('切换回本地工作区后，需要重新登录企业服务器才能再次使用企业模式。继续吗？')) return
  try {
    await switchAppMode('local')
    window.location.reload()
  } catch (error) {
    enterpriseState.error = errorMessage(error)
  }
}
</script>

<style scoped>
.enterprise-login {
  min-height: 100vh;
  display: flex;
  align-items: center;
  justify-content: center;
  padding: 32px 16px;
}

.login-card {
  width: 100%;
  background: #fff;
}

.login-title {
  font-size: 18px;
  font-weight: 700;
}

.login-desc {
  line-height: 1.7;
}
</style>
