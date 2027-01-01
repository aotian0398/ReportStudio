<template>
  <v-app>
    <v-navigation-drawer permanent width="208" class="app-drawer">
      <div class="brand">
        <div class="brand-logo">BI</div>
        <div>
          <div class="brand-title">ReportStudio</div>
          <div class="brand-subtitle">BI Agent</div>
        </div>
      </div>
      <v-list nav density="comfortable" class="px-2">
        <v-list-item
          v-for="item in navItems"
          :key="item.to"
          :to="item.to"
          :prepend-icon="item.icon"
          :title="item.title"
          rounded="lg"
          color="primary"
        />
      </v-list>
      <template #append>
        <div class="drawer-footer">
          <div class="d-flex align-center ga-2">
            <span class="status-dot" :class="connected ? 'ok' : 'off'" />
            <span class="text-caption">{{ statusText }}</span>
          </div>
          <div v-if="workspace" class="text-caption muted workspace-path mono" :title="workspace">
            {{ workspace }}
          </div>
          <div
            v-else-if="enterpriseState.mode === 'enterprise'"
            class="text-caption muted workspace-path mono"
            :title="enterpriseState.serverUrl"
          >
            {{ enterpriseState.serverUrl }}
          </div>
          <div v-if="connectionError" class="text-caption text-error mt-1">{{ connectionError }}</div>
          <v-btn
            v-if="enterpriseState.mode === 'enterprise' && enterpriseState.loggedIn"
            size="small"
            variant="text"
            class="mt-1 px-0"
            prepend-icon="mdi-logout"
            @click="logout"
          >
            退出登录
          </v-btn>
        </div>
      </template>
    </v-navigation-drawer>

    <v-main class="app-main">
      <EnterpriseLogin v-if="showLogin" @logged-in="onLoggedIn" />
      <router-view v-else :key="viewEpoch" />
    </v-main>
  </v-app>
</template>

<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import { api, isTauri } from './lib/api'
import { resolveBackendConnection } from './lib/backend'
import { enterpriseState, logoutEnterprise } from './lib/enterprise'
import EnterpriseLogin from './components/EnterpriseLogin.vue'

const navItems = [
  { to: '/report', title: '报告', icon: 'mdi-auto-fix' },
  { to: '/connections', title: '数据源', icon: 'mdi-database' },
  { to: '/knowledge', title: '知识库', icon: 'mdi-book-open-variant' },
  { to: '/settings', title: '设置', icon: 'mdi-cog-outline' },
]

const connected = ref(false)
const connectionError = ref('')
const workspace = ref('')
const viewEpoch = ref(0)

const showLogin = computed(() => enterpriseState.mode === 'enterprise' && !enterpriseState.loggedIn)
const statusText = computed(() => {
  if (enterpriseState.mode === 'enterprise' && !enterpriseState.loggedIn) return '需要登录企业服务器'
  if (connected.value) return enterpriseState.mode === 'enterprise' ? '企业服务器已连接' : '本地服务已连接'
  return connectionError.value ? '连接失败' : '正在连接…'
})

async function connectApp() {
  try {
    const connection = await resolveBackendConnection()
    const health = await api.health()
    connected.value = true
    connectionError.value = ''
    workspace.value = enterpriseState.mode === 'enterprise' ? '' : health.workspace || connection.info.workspace
    if (isTauri) document.title = `${health.name} ${health.version}`
  } catch (error) {
    connected.value = false
    const message = error instanceof Error ? error.message : String(error)
    if (enterpriseState.mode === 'enterprise') {
      if (enterpriseState.loggedIn) enterpriseState.error = message
    } else {
      connectionError.value = message
    }
  }
}

async function onLoggedIn() {
  viewEpoch.value++
  await connectApp()
}

async function logout() {
  await logoutEnterprise()
  connected.value = false
  workspace.value = ''
  viewEpoch.value++
}

onMounted(async () => {
  if (showLogin.value) return
  await connectApp()
})
</script>

<style scoped>
.app-drawer {
  border-right: 1px solid #e2e8f0;
}

.app-main {
  background: #f1f5f9;
  min-height: 100vh;
}

.drawer-footer {
  padding: 12px 16px 16px;
  border-top: 1px solid #e2e8f0;
}

.workspace-path {
  margin-top: 6px;
  white-space: nowrap;
  overflow: hidden;
  text-overflow: ellipsis;
}

.status-dot {
  width: 8px;
  height: 8px;
  border-radius: 50%;
  display: inline-block;
}

.status-dot.ok {
  background: #10b981;
}

.status-dot.off {
  background: #f59e0b;
}
</style>
