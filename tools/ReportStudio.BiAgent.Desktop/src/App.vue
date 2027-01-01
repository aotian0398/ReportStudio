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
            <span class="text-caption">{{ connected ? '本地服务已连接' : connectionError ? '连接失败' : '正在连接…' }}</span>
          </div>
          <div v-if="workspace" class="text-caption muted workspace-path mono" :title="workspace">
            {{ workspace }}
          </div>
          <div v-if="connectionError" class="text-caption text-error mt-1">{{ connectionError }}</div>
        </div>
      </template>
    </v-navigation-drawer>

    <v-main class="app-main">
      <router-view />
    </v-main>
  </v-app>
</template>

<script setup lang="ts">
import { onMounted, ref } from 'vue'
import { api, isTauri } from './lib/api'
import { resolveBackendConnection } from './lib/backend'

const navItems = [
  { to: '/report', title: '报告', icon: 'mdi-auto-fix' },
  { to: '/connections', title: '数据源', icon: 'mdi-database' },
  { to: '/knowledge', title: '知识库', icon: 'mdi-book-open-variant' },
  { to: '/settings', title: '设置', icon: 'mdi-cog-outline' },
]

const connected = ref(false)
const connectionError = ref('')
const workspace = ref('')

onMounted(async () => {
  try {
    const connection = await resolveBackendConnection()
    const health = await api.health()
    connected.value = true
    workspace.value = health.workspace || connection.info.workspace
    if (isTauri) document.title = `${health.name} ${health.version}`
  } catch (error) {
    connectionError.value = error instanceof Error ? error.message : String(error)
  }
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
