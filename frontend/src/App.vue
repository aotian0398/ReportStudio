<template>
  <v-app>
    <template v-if="!isAuthPage && !isBarePage">
      <v-navigation-drawer
        v-model="drawer"
        :rail="rail && !isMobile"
        :rail-width="64"
        :width="220"
        :permanent="!isMobile"
        :temporary="isMobile"
        class="app-sidebar"
      >
        <div class="sidebar-logo">
          <div class="logo-mark">
            <v-icon icon="mdi-file-document-outline" size="18" />
          </div>
          <div v-if="!rail || isMobile" class="logo-text">
            <div class="logo-title">ReportStudio</div>
            <div class="logo-sub">{{ t('报告工坊') }}</div>
          </div>
        </div>

        <div class="sidebar-scroll">
          <template v-for="section in navSections" :key="section.title">
            <div class="nav-section-label">{{ t(section.title) }}</div>
            <v-list nav density="comfortable">
              <v-list-item
                v-for="item in section.items"
                :key="item.to"
                :to="item.to"
                :prepend-icon="rail && !isMobile ? undefined : item.icon"
                :title="rail && !isMobile ? undefined : t(item.title)"
                rounded="lg"
                @click="isMobile && (drawer = false)"
              >
                <template v-if="rail && !isMobile" #prepend>
                  <v-tooltip :text="t(item.title)" location="end" open-delay="200">
                    <template #activator="{ props }">
                      <v-icon v-bind="props" :icon="item.icon" size="19" />
                    </template>
                  </v-tooltip>
                </template>
              </v-list-item>
            </v-list>

            <template v-if="section.title === '工作台'">
              <div v-if="!rail || isMobile" class="nav-section-label nav-project-label">
                {{ t('项目管理') }}
                <router-link to="/projects" class="nav-project-manage">{{ t('管理') }}</router-link>
              </div>
              <v-list v-if="!rail || isMobile" nav density="compact" class="project-tree">
                <v-list-group
                  v-for="project in projectTree"
                  :key="project.id"
                  :model-value="expandedProject === project.id"
                  density="compact"
                  @update:model-value="(open) => setProjectOpen(project.id, open)"
                >
                  <template #activator="{ props }">
                    <v-list-item v-bind="props" rounded="lg" :title="project.name">
                      <template #append>
                        <span class="nav-badge">{{ project.total }}</span>
                      </template>
                    </v-list-item>
                  </template>
                  <template v-for="kind in projectKinds" :key="kind.key">
                    <v-list-item
                      :active="isProjectLeafActive(project, kind)"
                      :color="isProjectLeafActive(project, kind) ? 'primary' : undefined"
                      :prepend-icon="kind.icon"
                      :title="t(kind.title)"
                      rounded="lg"
                      density="compact"
                      class="project-leaf"
                      @click="openProjectLeaf(project, kind)"
                    >
                      <template #append>
                        <span class="nav-badge">{{ project[kind.key] }}</span>
                      </template>
                    </v-list-item>
                    <v-list-item
                      v-for="folder in projectFolders(project, kind)"
                      :key="kind.key + ':' + folder.name"
                      :active="folder.active"
                      :color="folder.active ? 'primary' : undefined"
                      prepend-icon="mdi-folder-outline"
                      :title="folder.name"
                      rounded="lg"
                      density="compact"
                      class="project-folder"
                      @click="openFolder(project, kind, folder.name)"
                    />
                  </template>
                </v-list-group>
                <v-list-item
                  v-if="!projectTree.length"
                  to="/projects"
                  prepend-icon="mdi-folder-outline"
                  :title="t('新建第一个项目')"
                  rounded="lg"
                />
              </v-list>
              <v-list v-else nav density="compact">
                <v-list-item
                  to="/projects"
                  prepend-icon="mdi-folder-multiple-outline"
                  rounded="lg"
                  @click="isMobile && (drawer = false)"
                >
                  <template #prepend>
                    <v-tooltip :text="t('项目管理')" location="end" open-delay="200">
                      <template #activator="{ props }">
                        <v-icon v-bind="props" icon="mdi-folder-multiple-outline" size="19" />
                      </template>
                    </v-tooltip>
                  </template>
                </v-list-item>
              </v-list>
            </template>
          </template>
        </div>

        <template #append>
          <div class="sidebar-footer">
            <v-list v-if="!isMobile" nav density="compact">
              <v-list-item
                :prepend-icon="rail ? 'mdi-chevron-right' : 'mdi-chevron-left'"
                :title="rail ? t('展开菜单') : t('收起菜单')"
                rounded="lg"
                @click.stop="rail = !rail"
              />
            </v-list>
            <div v-if="!rail || isMobile" class="sidebar-icp">
              <a
                class="site-footer-link"
                href="http://beian.miit.gov.cn/"
                target="_blank"
                rel="noopener noreferrer"
              >{{ t('鲁ICP备2026079071号') }}</a>
            </div>
          </div>
        </template>
      </v-navigation-drawer>

      <v-main>
        <header class="app-header">
          <div class="app-header-left">
            <v-btn
              class="header-icon-btn"
              variant="text"
              :icon="isMobile ? 'mdi-menu' : rail ? 'mdi-menu' : 'mdi-menu-open'"
              :ripple="false"
              :title="isMobile ? t('打开菜单') : rail ? t('展开菜单') : t('收起菜单')"
              :aria-label="isMobile ? t('打开菜单') : rail ? t('展开菜单') : t('收起菜单')"
              @click="toggleSidebar"
            />
            <div class="app-breadcrumb">
              <v-icon :icon="breadcrumbIcon" size="15" />
              <span class="crumb" :title="breadcrumbProject">{{ breadcrumbProject }}</span>
              <v-icon icon="mdi-chevron-right" size="14" class="crumb-sep" />
              <span class="crumb-current">{{ currentTitle }}</span>
            </div>
          </div>

          <div class="app-header-right">
            <v-menu v-if="auth.isAuthenticated" location="bottom end" offset="8">
              <template #activator="{ props }">
                <button
                  v-bind="props"
                  class="tenant-switch"
                  type="button"
                  :title="t('当前租户：{name}', { name: auth.activeTenant?.name || t('未绑定') })"
                >
                  <v-icon icon="mdi-office-building-outline" size="17" />
                  <span class="tenant-name">{{ auth.activeTenant?.name || t('未绑定租户') }}</span>
                  <span v-if="auth.activeTenant?.role" class="tenant-role">
                    {{ tenantRoleLabel(auth.activeTenant.role) }}
                  </span>
                  <v-icon v-if="auth.tenants.length > 1" icon="mdi-chevron-down" size="16" />
                </button>
              </template>
              <v-list density="compact" min-width="240">
                <v-list-subheader>{{ t('切换租户') }}</v-list-subheader>
                <v-list-item
                  v-for="tenant in auth.tenants"
                  :key="tenant.id"
                  :active="tenant.id === auth.activeTenant?.id"
                  @click="switchTenant(tenant.id)"
                >
                  <v-list-item-title>{{ tenant.name }}</v-list-item-title>
                  <v-list-item-subtitle>{{ tenantRoleLabel(tenant.role) }}</v-list-item-subtitle>
                  <template #append>
                    <v-icon v-if="tenant.id === auth.activeTenant?.id" icon="mdi-check" size="16" />
                  </template>
                </v-list-item>
                <v-divider v-if="auth.tenants.length" class="my-1" />
                <v-list-item
                  v-if="auth.canManageTenant"
                  prepend-icon="mdi-account-multiple-outline"
                  :title="t('租户成员')"
                  to="/tenant/members"
                />
              </v-list>
            </v-menu>

            <v-btn
              class="header-icon-btn"
              variant="text"
              :icon="ui.isDark ? 'mdi-white-balance-sunny' : 'mdi-weather-night'"
              :ripple="false"
              :title="ui.isDark ? t('切换到浅色模式') : t('切换到深色模式')"
              :aria-label="ui.isDark ? t('切换到浅色模式') : t('切换到深色模式')"
              @click="ui.toggleDark"
            />
            <v-btn
              class="header-icon-btn"
              variant="text"
              icon="mdi-palette-outline"
              :ripple="false"
              :title="t('主题设置')"
              :aria-label="t('主题设置')"
              @click="ui.themeDrawer = true"
            />
            <LocaleSwitcher />
            <v-btn
              class="header-icon-btn"
              variant="text"
              icon="mdi-help-circle-outline"
              :ripple="false"
              :title="t('使用帮助')"
              :aria-label="t('使用帮助')"
              to="/help"
            />
            <v-btn
              class="header-icon-btn"
              variant="text"
              :icon="isFullscreen ? 'mdi-fullscreen-exit' : 'mdi-fullscreen'"
              :ripple="false"
              :title="isFullscreen ? t('退出全屏') : t('全屏')"
              :aria-label="isFullscreen ? t('退出全屏') : t('全屏')"
              @click="toggleFullscreen"
            />
            <div class="header-divider" />

            <v-menu v-if="auth.isAuthenticated" location="bottom end" offset="10">
              <template #activator="{ props }">
                <button v-bind="props" class="header-user" type="button">
                  <v-avatar size="30" color="primary">
                    <span class="text-caption font-weight-bold text-white">{{ initials }}</span>
                  </v-avatar>
                  <div class="user-meta">
                    <span class="user-name">{{ auth.user?.email }}</span>
                    <span class="user-role">{{ roleLabel }}</span>
                  </div>
                  <v-icon icon="mdi-chevron-down" size="16" class="text-medium-emphasis" />
                </button>
              </template>
              <v-list density="compact" min-width="250" class="py-1">
                <v-list-item
                  :title="auth.user?.email"
                  :subtitle="roleLabel"
                  prepend-icon="mdi-account-circle-outline"
                />
                <v-divider class="my-1" />
                <v-list-item
                  v-if="auth.isPlatformAdmin"
                  prepend-icon="mdi-account-cog-outline"
                  :title="t('用户管理')"
                  to="/admin/users"
                />
                <v-list-item prepend-icon="mdi-file-document-outline" :title="t('生成报告')" to="/generate" />
                <v-divider class="my-1" />
                <v-list-item prepend-icon="mdi-logout" :title="t('退出登录')" base-color="error" @click="onLogout" />
              </v-list>
            </v-menu>

            <v-btn v-else color="primary" size="small" to="/login">{{ t('登录') }}</v-btn>
          </div>
        </header>

        <div class="app-body">
          <div class="app-content">
            <router-view v-slot="{ Component }">
              <transition name="fade-transform" mode="out-in">
                <component :is="Component" />
              </transition>
            </router-view>
          </div>
        </div>
      </v-main>
    </template>

    <v-main v-else-if="isAuthPage" class="auth-main">
      <router-view />
    </v-main>

    <router-view v-else />

    <ThemeDrawer v-model="ui.themeDrawer" />
  </v-app>
</template>

<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref, watch, watchEffect } from 'vue'
import { foldersFor, loadFolders } from './lib/folders'
import { useRoute, useRouter } from 'vue-router'
import { useDisplay, useLocale, useTheme } from 'vuetify'
import ThemeDrawer from './components/ThemeDrawer.vue'
import LocaleSwitcher from './components/LocaleSwitcher.vue'
import { localeMeta, useI18n } from './i18n'
import { applyCssTheme, applyVuetifyTheme } from './lib/theme'
import { apiFetch } from './lib/api'
import { useAuthStore } from './stores/auth'
import { useFeatureStore } from './stores/features'
import { useUiStore } from './stores/ui'

const auth = useAuthStore()
const features = useFeatureStore()
const ui = useUiStore()
const theme = useTheme()
const vuetifyLocale = useLocale()
const { t, locale: uiLocale } = useI18n()
const route = useRoute()
const router = useRouter()
const { mobile: isMobile } = useDisplay()

const drawer = ref(!isMobile.value)
const rail = ref(false)
const isFullscreen = ref(false)

watch(
  () => [uiLocale.value, localeMeta().vuetify || 'en'] as const,
  ([, vuetifyCode]) => {
    vuetifyLocale.current.value = vuetifyCode
  },
  { immediate: true },
)

watch(
  () => [ui.mode, ui.primary, ui.systemDark] as const,
  () => {
    theme.global.name.value = ui.isDark ? 'dark' : 'light'
    applyVuetifyTheme(theme, ui.primary)
    applyCssTheme(ui.primary, ui.isDark)
  },
  { immediate: true },
)

type ProjectNode = {
  id: string
  name: string
  total: number
  datasources: number
  metrics: number
  tables: number
  tableLayouts: number
  templates: number
  dashboards: number
  parameters: number
  schedules: number
  alerts: number
  isDefault: boolean
}

const projectTree = ref<ProjectNode[]>([])

/// Only one project is expanded at a time; it follows the current ?project= value.
const expandedProject = ref('')

function setProjectOpen(id: string, open: boolean) {
  expandedProject.value = open ? id : ''
}

function isProjectLeafActive(project: ProjectNode, kind: { path: string }) {
  return route.path === kind.path && String(route.query.project || '').trim() === project.id
}

function openProjectLeaf(project: ProjectNode, kind: { path: string }) {
  expandedProject.value = project.id
  void router.push({ path: kind.path, query: { project: project.id } })
  if (isMobile.value) drawer.value = false
}

/// Expands the project referenced by the current URL (deep link / refresh / back).
function syncExpandedFromRoute() {
  const project = String(route.query.project || '').trim()
  if (!project) return
  if (projectTree.value.some((item) => item.id === project)) expandedProject.value = project
}

/// The five node types shown under every project in the sidebar.
const projectKinds: { key: keyof ProjectNode; title: string; path: string; icon: string }[] = [
  { key: 'datasources', title: '数据源', path: '/datasources', icon: 'mdi-database-outline' },
  { key: 'metrics', title: '度量值', path: '/metrics', icon: 'mdi-chart-box-outline' },
  { key: 'tables', title: '表格', path: '/tables', icon: 'mdi-table-large' },
  { key: 'tableLayouts', title: '表格布局', path: '/table-layouts', icon: 'mdi-table-cog' },
  { key: 'templates', title: '模板', path: '/templates', icon: 'mdi-file-word-outline' },
  { key: 'dashboards', title: '报告设计器', path: '/dashboards', icon: 'mdi-monitor-dashboard' },
  { key: 'parameters', title: '参数', path: '/parameters', icon: 'mdi-tune-variant' },
  { key: 'schedules', title: '定时任务', path: '/schedules', icon: 'mdi-clock-outline' },
  { key: 'alerts', title: '告警', path: '/alerts', icon: 'mdi-bell-alert-outline' },
]

async function loadProjectTree() {
  if (isAuthPage.value || isBarePage.value) return
  try {
    projectTree.value = await apiFetch<ProjectNode[]>('/api/projects')
    syncExpandedFromRoute()
  } catch {
    projectTree.value = []
  }
  void loadFolders()
}

/// Folders shown under one kind of one project (empty when the kind has none).
function projectFolders(project: ProjectNode, kind: { key: string }) {
  if (!project[kind.key as keyof ProjectNode]) return []
  return foldersFor(kindFolderKey(kind.key), project.name).map((name) => ({
    name,
    active: String(route.query.folder || '') === name,
  }))
}

/// Sidebar kind key → backend definition kind.
function kindFolderKey(key: string) {
  const map: Record<string, string> = {
    datasources: 'datasource',
    metrics: 'metric',
    tables: 'table',
    tableLayouts: 'tableLayout',
    templates: 'template',
    dashboards: 'dashboard',
    parameters: 'parameter',
    schedules: 'schedule',
    alerts: 'alert',
  }
  return map[key] || key
}

function openFolder(project: ProjectNode, kind: { path: string }, folder: string) {
  expandedProject.value = project.id
  void router.push({ path: kind.path, query: { project: project.name, folder } })
  if (isMobile.value) drawer.value = false
}

type NavItem = { title: string; to: string; icon: string; admin?: boolean; owner?: boolean }
type NavSection = { title: string; items: NavItem[] }

const allSections: NavSection[] = [
  {
    title: '工作台',
    items: [
      { title: '概览', to: '/', icon: 'mdi-view-dashboard-outline' },
      { title: 'AI 助手', to: '/agent', icon: 'mdi-robot-outline' },
      { title: '报告设计器', to: '/dashboards', icon: 'mdi-monitor-dashboard' },
      { title: '生成报告', to: '/generate', icon: 'mdi-play-circle-outline' },
      { title: '定时任务', to: '/schedules', icon: 'mdi-clock-outline' },
      { title: '告警', to: '/alerts', icon: 'mdi-bell-alert-outline' },
      { title: '指标快照', to: '/metric-snapshots', icon: 'mdi-camera-outline' },
    ],
  },
  {
    title: '系统',
    items: [
      { title: '抽取缓存', to: '/extracts', icon: 'mdi-database-cog-outline' },
      { title: '查询诊断', to: '/diagnostics', icon: 'mdi-progress-clock', owner: true },
      { title: '租户成员', to: '/tenant/members', icon: 'mdi-account-multiple-outline', owner: true },
      { title: '用户管理', to: '/admin/users', icon: 'mdi-account-cog-outline', admin: true },
      { title: '使用帮助', to: '/help', icon: 'mdi-help-circle-outline' },
    ],
  },
]

const navSections = computed(() =>
  allSections
    .map((section) => ({
      ...section,
      items: section.items.filter(
        (item) => (!item.admin || auth.isPlatformAdmin) && (!item.owner || auth.canManageTenant),
      ),
    }))
    .filter((section) => section.items.length > 0),
)

const isAuthPage = computed(() => route.name === 'login' || route.name === 'register')
const isBarePage = computed(() => route.name === 'dashboard-designer')
const currentTitle = computed(() => t((route.meta.title as string) || '概览'))

/// Project-scoped list pages read their current project from ?project=; without it they show all projects.
const projectScopedPrefixes = [
  '/datasources',
  '/metrics',
  '/tables',
  '/table-layouts',
  '/templates',
  '/dashboards',
  '/parameters',
  '/schedules',
  '/alerts',
  '/metric-snapshots',
  '/generate',
  '/agent',
]
const isProjectScopedRoute = computed(() =>
  projectScopedPrefixes.some((path) => route.path === path || route.path.startsWith(path + '/')),
)
const breadcrumbProject = computed(() => {
  const fromQuery = String(route.query.project || '').trim()
  if (fromQuery) return fromQuery
  return isProjectScopedRoute.value ? t('全部项目') : 'ReportStudio'
})
const breadcrumbIcon = computed(() =>
  isProjectScopedRoute.value || String(route.query.project || '').trim()
    ? 'mdi-folder-outline'
    : 'mdi-home-outline',
)

watchEffect(() => {
  if (typeof document !== 'undefined') document.title = `${currentTitle.value} · ReportStudio`
})

const initials = computed(() => {
  const email = auth.user?.email || ''
  return email.slice(0, 1).toUpperCase() || 'U'
})

function tenantRoleLabel(role?: string | null) {
  if (!role) return t('成员')
  const lower = role.toLowerCase()
  if (lower === 'owner') return t('所有者')
  if (lower === 'member') return t('成员')
  return role
}

const roleLabel = computed(() => (auth.isPlatformAdmin ? t('平台管理员') : t('普通用户')))

onMounted(loadProjectTree)
watch(() => route.fullPath, loadProjectTree)
watch(() => route.query.project, syncExpandedFromRoute)

watch(isMobile, (value) => {
  drawer.value = !value
  if (value) rail.value = false
})

function toggleSidebar() {
  if (isMobile.value) drawer.value = !drawer.value
  else rail.value = !rail.value
}

function syncFullscreen() {
  isFullscreen.value = !!document.fullscreenElement
}

async function toggleFullscreen() {
  try {
    if (!document.fullscreenElement) await document.documentElement.requestFullscreen?.()
    else await document.exitFullscreen?.()
  } catch {
    /* fullscreen can be blocked by the browser */
  }
}

const colorScheme = window.matchMedia('(prefers-color-scheme: dark)')

function syncSystemTheme() {
  ui.setSystemDark(colorScheme.matches)
}

watch(
  () => auth.isAuthenticated,
  (authenticated) => {
    if (authenticated) features.fetch()
  },
  { immediate: true },
)

onMounted(() => {
  if (auth.user === null) auth.fetchMe()
  document.addEventListener('fullscreenchange', syncFullscreen)
  colorScheme.addEventListener('change', syncSystemTheme)
  syncSystemTheme()
})

onBeforeUnmount(() => {
  document.removeEventListener('fullscreenchange', syncFullscreen)
  colorScheme.removeEventListener('change', syncSystemTheme)
})

async function switchTenant(tenantId: string) {
  if (!tenantId || tenantId === auth.activeTenant?.id) return
  try {
    await auth.switchTenant(tenantId)
  } catch (e: any) {
    alert(e?.message || t('切换租户失败'))
  }
}

async function onLogout() {
  await auth.logout()
  router.push('/login')
}
</script>

<style scoped>
.tenant-switch,
.header-user {
  white-space: nowrap;
}
</style>
