import { createRouter, createWebHashHistory } from 'vue-router'
import ReportView from './views/ReportView.vue'
import ConnectionsView from './views/ConnectionsView.vue'
import KnowledgeView from './views/KnowledgeView.vue'
import SettingsView from './views/SettingsView.vue'

const router = createRouter({
  history: createWebHashHistory(),
  routes: [
    { path: '/', redirect: '/report' },
    { path: '/report', name: 'report', component: ReportView },
    { path: '/connections', name: 'connections', component: ConnectionsView },
    { path: '/knowledge', name: 'knowledge', component: KnowledgeView },
    { path: '/settings', name: 'settings', component: SettingsView },
  ],
})

export default router
