<template>
  <div style="padding: 24px; font-family: sans-serif;">
    <h1>ReportStudio</h1>
    <p v-if="denied" style="color: var(--rs-danger-deep);">{{ $t('无权限访问该页面（需要平台管理员账号）。') }}</p>
    <div v-if="auth.loading">{{ $t('加载中…') }}</div>
    <div v-else-if="auth.isAuthenticated">
      <p>{{ $t('已登录：') }}<strong>{{ auth.user?.email }}</strong>（{{ auth.user?.role }}）</p>
      <p v-if="auth.user?.defaultTenantId">{{ $t('默认租户：') }}{{ auth.user.defaultTenantId }}</p>
      <p>
        <router-link v-if="auth.isPlatformAdmin" to="/admin/users">{{ $t('平台用户管理') }}</router-link>
      </p>
      <p><button @click="onLogout">{{ $t('退出登录') }}</button></p>
    </div>
    <div v-else>
      <p>{{ $t('你尚未登录。') }}</p>
      <p>
        <router-link to="/login">{{ $t('登录') }}</router-link> |
        <router-link to="/register">{{ $t('注册') }}</router-link>
      </p>
    </div>
    <hr />
    <p style="color: var(--rs-text-secondary);">{{ $t('提示：当前为 Vue 前端骨架阶段，原有业务页面（数据源/模板/报表等）仍在迁移中；业务 API 仍可通过原方式（API Key）调用。') }}</p>
  </div>
</template>

<script setup lang="ts">
import { computed, onMounted } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { useAuthStore } from '../stores/auth'

const auth = useAuthStore()
const router = useRouter()
const route = useRoute()
const denied = computed(() => route.query.denied === '1')

onMounted(() => {
  auth.fetchMe()
})

async function onLogout() {
  await auth.logout()
  router.push('/login')
}
</script>
