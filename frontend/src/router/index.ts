import { createRouter, createWebHistory } from 'vue-router'
import OverviewView from '../views/OverviewView.vue'
import LoginView from '../views/LoginView.vue'
import RegisterView from '../views/RegisterView.vue'
import AdminUsersView from '../views/AdminUsersView.vue'
import DatasourcesView from '../views/DatasourcesView.vue'
import MetricsView from '../views/MetricsView.vue'
import TablesView from '../views/TablesView.vue'
import TableLayoutsView from '../views/TableLayoutsView.vue'
import ExtractsView from '../views/ExtractsView.vue'
import DiagnosticsView from '../views/DiagnosticsView.vue'
import TemplatesView from '../views/TemplatesView.vue'
import ProjectsView from '../views/ProjectsView.vue'
import ParametersView from '../views/ParametersView.vue'
import SchedulesView from '../views/SchedulesView.vue'
import AlertsView from '../views/AlertsView.vue'
import MetricSnapshotsView from '../views/MetricSnapshotsView.vue'
import GenerateView from '../views/GenerateView.vue'
import HelpView from '../views/HelpView.vue'
import DashboardsView from '../views/DashboardsView.vue'
import DashboardDesignerView from '../views/DashboardDesignerView.vue'
import TenantMembersView from '../views/TenantMembersView.vue'
import AgentView from '../views/AgentView.vue'
import { useAuthStore } from '../stores/auth'

const router = createRouter({
  history: createWebHistory(),
  routes: [
    { path: '/', name: 'home', component: OverviewView, meta: { title: '概览', requiresAuth: true } },
    { path: '/agent', name: 'agent', component: AgentView, meta: { title: 'AI 助手', requiresAuth: true } },
    { path: '/login', name: 'login', component: LoginView, meta: { title: '登录' } },
    { path: '/register', name: 'register', component: RegisterView, meta: { title: '注册' } },
    {
      path: '/admin/users',
      name: 'admin-users',
      component: AdminUsersView,
      meta: { requiresAdmin: true, requiresAuth: true, title: '用户管理' },
    },
    { path: '/projects', name: 'projects', component: ProjectsView, meta: { title: '项目管理', requiresAuth: true } },
    { path: '/parameters', name: 'parameters', component: ParametersView, meta: { title: '参数', requiresAuth: true } },
    { path: '/schedules', name: 'schedules', component: SchedulesView, meta: { title: '定时任务', requiresAuth: true } },
    { path: '/alerts', name: 'alerts', component: AlertsView, meta: { title: '告警', requiresAuth: true } },
    { path: '/metric-snapshots', name: 'metric-snapshots', component: MetricSnapshotsView, meta: { title: '指标快照', requiresAuth: true } },
    { path: '/datasources', name: 'datasources', component: DatasourcesView, meta: { title: '数据源', requiresAuth: true } },
    { path: '/metrics', name: 'metrics', component: MetricsView, meta: { title: '度量值', requiresAuth: true } },
    { path: '/tables', name: 'tables', component: TablesView, meta: { title: '表格', requiresAuth: true } },
    { path: '/table-layouts', name: 'table-layouts', component: TableLayoutsView, meta: { title: '表格布局', requiresAuth: true } },
    { path: '/extracts', name: 'extracts', component: ExtractsView, meta: { title: '抽取缓存', requiresAuth: true } },
    { path: '/diagnostics', name: 'diagnostics', component: DiagnosticsView, meta: { title: '查询诊断', requiresAuth: true } },
    { path: '/templates', name: 'templates', component: TemplatesView, meta: { title: '模板', requiresAuth: true } },
    { path: '/generate', name: 'generate', component: GenerateView, meta: { title: '生成报告', requiresAuth: true } },
    { path: '/dashboards', name: 'dashboards', component: DashboardsView, meta: { title: '报告设计器', requiresAuth: true } },
    {
      path: '/dashboards/:id',
      name: 'dashboard-designer',
      component: DashboardDesignerView,
      meta: { title: '报告设计器', requiresAuth: true },
    },
    { path: '/help', name: 'help', component: HelpView, meta: { title: '使用帮助' } },
    {
      path: '/tenant/members',
      name: 'tenant-members',
      component: TenantMembersView,
      meta: { title: '租户成员', requiresAuth: true },
    },
  ],
})

router.beforeEach(async (to) => {
  const auth = useAuthStore()
  // Wait for the session even when App.vue already started the same request,
  // otherwise a deep link to an admin page can be rejected before the user loads.
  if (auth.user === null) {
    await auth.fetchMe()
  }

  // 未登录不要进入业务页面：否则 OverviewView 会请求 /api/state 并报 401。
  if (to.meta.requiresAuth && !auth.isAuthenticated) {
    return { path: '/login', query: to.fullPath === '/' ? {} : { redirect: to.fullPath } }
  }

  if ((to.name === 'login' || to.name === 'register') && auth.isAuthenticated) {
    return { path: '/' }
  }

  if (to.meta.requiresAdmin && !auth.isPlatformAdmin) {
    return { path: '/', query: { denied: '1' } }
  }
})

export default router
