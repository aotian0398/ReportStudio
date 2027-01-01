<template>
  <div class="page">
    <div class="page-header">
      <div>
        <h1 class="page-title">数据源</h1>
        <div class="page-desc">注册数据库连接后，Agent 会自动探索表结构与数据并自行建模。连接只保存在本地工作区，查询始终只读。</div>
      </div>
      <v-btn color="primary" variant="flat" prepend-icon="mdi-plus" @click="openCreate">添加数据库连接</v-btn>
    </div>

    <v-alert type="info" variant="tonal" density="compact" border="start" class="mb-4">
      连接串与密码只保存在工作区 <span class="mono">data/</span> 目录中，不会出现在 Agent 的工具结果或模型上下文里；所有 <span class="mono">db_*</span> 工具只允许单条 SELECT / WITH 查询。
    </v-alert>

    <v-alert v-if="pageError" type="error" variant="tonal" density="compact" class="mb-3 closable" @click:close="pageError = ''">{{ pageError }}</v-alert>
    <v-alert v-if="pageNotice" type="success" variant="tonal" density="compact" class="mb-3 closable" @click:close="pageNotice = ''">{{ pageNotice }}</v-alert>

    <v-card variant="flat" border>
      <v-table hover>
        <thead>
          <tr>
            <th>名称 / ID</th>
            <th>类型</th>
            <th>目标</th>
            <th>项目</th>
            <th class="text-right">操作</th>
          </tr>
        </thead>
        <tbody>
          <tr v-for="connection in connections" :key="connection.id">
            <td>
              <div class="font-weight-medium">{{ connection.name }}</div>
              <div class="text-caption muted mono">{{ connection.id }}</div>
            </td>
            <td><v-chip size="small" variant="tonal" color="primary">{{ typeLabel(connection.type) }}</v-chip></td>
            <td class="target-cell">
              <span v-if="connection.hasConnectionString" class="muted">已配置连接串（已隐藏）</span>
              <span v-else class="mono">{{ connection.filePath || '—' }}</span>
            </td>
            <td>{{ connection.project }}</td>
            <td class="text-right text-no-wrap">
              <v-btn size="small" variant="text" :loading="testingId === connection.id" @click="testExisting(connection)">测试</v-btn>
              <v-btn size="small" variant="text" @click="openEdit(connection)">编辑</v-btn>
              <v-btn size="small" variant="text" color="error" @click="remove(connection)">删除</v-btn>
            </td>
          </tr>
          <tr v-if="loading">
            <td colspan="5" class="text-center muted py-6">加载中…</td>
          </tr>
          <tr v-if="!loading && connections.length === 0">
            <td colspan="5" class="text-center muted py-8">
              还没有数据库连接。点击右上角「添加数据库连接」开始，例如先连接一个 SQLite 文件或 PostgreSQL 数据库。
            </td>
          </tr>
        </tbody>
      </v-table>
    </v-card>

    <v-dialog v-model="dialogOpen" max-width="640" persistent>
      <v-card rounded="xl">
        <v-card-title class="d-flex align-center ga-2">
          <v-icon icon="mdi-database-plus-outline" />
          {{ editingId ? '编辑数据库连接' : '添加数据库连接' }}
          <v-spacer />
          <v-btn variant="text" icon="mdi-close" :disabled="saving" @click="dialogOpen = false" />
        </v-card-title>
        <v-divider />
        <v-card-text class="pt-4 d-flex flex-column ga-3">
          <div class="d-flex ga-3">
            <v-text-field v-model="form.id" label="连接 ID *" placeholder="例如 sales" :disabled="!!editingId" hint="字母、数字、下划线、短横线；工具里用这个 id 引用连接" persistent-hint />
            <v-text-field v-model="form.name" label="显示名称" placeholder="例如 销售库" />
          </div>
          <v-select v-model="form.type" :items="dbTypes" label="数据库类型 *" />
          <template v-if="form.type === 'sqlite'">
            <v-text-field v-model="form.filePath" label="SQLite 文件路径 *" placeholder="D:\data\sales.db" hint="本机数据库文件的绝对路径（只读打开）" persistent-hint />
          </template>
          <template v-else>
            <v-textarea
              v-model="form.connectionString"
              label="连接字符串 *"
              rows="3"
              auto-grow
              :placeholder="placeholderFor(form.type)"
              :hint="editingId && editingHasSecret ? '已保存连接串，留空保持不变' : '例如 Host=localhost;Port=5432;Database=sales;Username=reader;Password=...'"
              persistent-hint
            />
          </template>
          <div class="d-flex ga-3">
            <v-text-field v-model="form.project" label="项目" placeholder="默认项目" />
            <v-text-field v-model="form.description" label="备注（可选）" />
          </div>
          <v-alert v-if="formMessage" :type="formMessageType" variant="tonal" density="compact">{{ formMessage }}</v-alert>
        </v-card-text>
        <v-card-actions class="px-4 pb-4">
          <v-btn variant="tonal" prepend-icon="mdi-connection" :loading="testing" :disabled="saving" @click="testForm">测试连接</v-btn>
          <v-spacer />
          <v-btn variant="text" :disabled="saving" @click="dialogOpen = false">取消</v-btn>
          <v-btn color="primary" variant="flat" :loading="saving" :disabled="testing" @click="save">保存</v-btn>
        </v-card-actions>
      </v-card>
    </v-dialog>
  </div>
</template>

<script setup lang="ts">
import { onMounted, reactive, ref } from 'vue'
import { api } from '../lib/api'
import type { ConnectionInput, ConnectionTestResult, ConnectionView } from '../lib/types'

const dbTypes = [
  { title: 'SQLite', value: 'sqlite' },
  { title: 'PostgreSQL', value: 'postgres' },
  { title: 'MySQL / MariaDB', value: 'mysql' },
  { title: 'SQL Server', value: 'sqlserver' },
  { title: 'ClickHouse', value: 'clickhouse' },
  { title: 'Oracle（需驱动）', value: 'oracle' },
  { title: '达梦 DM（需驱动）', value: 'dameng' },
  { title: '人大金仓 Kingbase', value: 'kingbase' },
  { title: 'OceanBase（MySQL 模式）', value: 'oceanbase' },
  { title: 'Apache Doris', value: 'doris' },
  { title: 'StarRocks', value: 'starrocks' },
]

const connections = ref<ConnectionView[]>([])
const loading = ref(false)
const pageError = ref('')
const pageNotice = ref('')
const testingId = ref<string | null>(null)

const dialogOpen = ref(false)
const editingId = ref<string | null>(null)
const editingHasSecret = ref(false)
const saving = ref(false)
const testing = ref(false)
const formMessage = ref('')
const formMessageType = ref<'success' | 'error'>('success')
const form = reactive<ConnectionInput>({
  id: '', name: '', type: 'sqlite', filePath: '', connectionString: '', project: '', description: '',
})

const typeLabel = (type: string) => dbTypes.find((item) => item.value === type)?.title ?? type

function placeholderFor(type: string): string {
  switch (type) {
    case 'postgres': return 'Host=localhost;Port=5432;Database=sales;Username=reader;Password=...'
    case 'mysql': return 'Server=localhost;Port=3306;Database=sales;User ID=reader;Password=...'
    case 'sqlserver': return 'Server=localhost;Database=sales;User Id=reader;Password=...;TrustServerCertificate=True'
    case 'clickhouse': return 'Host=localhost;Port=8123;Database=default;Username=default;Password=...'
    default: return '填写该数据库的 ADO.NET 连接字符串'
  }
}

async function load() {
  loading.value = true
  pageError.value = ''
  try {
    connections.value = await api.connections()
  } catch (error) {
    pageError.value = error instanceof Error ? error.message : String(error)
  } finally {
    loading.value = false
  }
}

function resetForm() {
  form.id = ''
  form.name = ''
  form.type = 'sqlite'
  form.filePath = ''
  form.connectionString = ''
  form.project = ''
  form.description = ''
  formMessage.value = ''
  editingHasSecret.value = false
}

function openCreate() {
  resetForm()
  editingId.value = null
  dialogOpen.value = true
}

function openEdit(connection: ConnectionView) {
  resetForm()
  editingId.value = connection.id
  editingHasSecret.value = connection.hasConnectionString
  form.id = connection.id
  form.name = connection.name
  form.type = connection.type
  form.filePath = connection.filePath
  form.project = connection.project
  form.description = connection.description ?? ''
  dialogOpen.value = true
}

function buildInput(): ConnectionInput {
  const input: ConnectionInput = {
    id: form.id?.trim(),
    name: form.name?.trim(),
    type: form.type,
    filePath: form.type === 'sqlite' ? form.filePath?.trim() : '',
    connectionString: form.type === 'sqlite' ? undefined : form.connectionString?.trim() || undefined,
    project: form.project?.trim() || undefined,
    description: form.description?.trim() || undefined,
  }
  return input
}

function showFormResult(result: ConnectionTestResult) {
  formMessage.value = result.ok ? `连接成功${result.version ? `，版本 ${result.version}` : ''}` : `连接失败：${result.message ?? '未知错误'}`
  formMessageType.value = result.ok ? 'success' : 'error'
}

async function testForm() {
  testing.value = true
  formMessage.value = ''
  try {
    const input = buildInput()
    const result = editingId.value && !form.connectionString
      ? await api.testConnection({ id: editingId.value })
      : await api.testConnection(input)
    showFormResult(result)
  } catch (error) {
    formMessage.value = error instanceof Error ? error.message : String(error)
    formMessageType.value = 'error'
  } finally {
    testing.value = false
  }
}

async function save() {
  saving.value = true
  formMessage.value = ''
  try {
    await api.saveConnection(buildInput())
    dialogOpen.value = false
    pageNotice.value = `连接「${form.name || form.id}」已保存`
    await load()
  } catch (error) {
    formMessage.value = error instanceof Error ? error.message : String(error)
    formMessageType.value = 'error'
  } finally {
    saving.value = false
  }
}

async function testExisting(connection: ConnectionView) {
  testingId.value = connection.id
  pageError.value = ''
  pageNotice.value = ''
  try {
    const result = await api.testConnection({ id: connection.id })
    if (result.ok) pageNotice.value = `连接「${connection.name}」测试成功${result.version ? `（版本 ${result.version}）` : ''}`
    else pageError.value = `连接「${connection.name}」测试失败：${result.message ?? '未知错误'}`
  } catch (error) {
    pageError.value = error instanceof Error ? error.message : String(error)
  } finally {
    testingId.value = null
  }
}

async function remove(connection: ConnectionView) {
  if (!window.confirm(`删除数据库连接「${connection.name}」？\n已建立的指标/表格不会自动删除，但引用该连接的数据源将无法读取。`)) return
  pageError.value = ''
  try {
    await api.deleteConnection(connection.id)
    pageNotice.value = `连接「${connection.name}」已删除`
    await load()
  } catch (error) {
    pageError.value = error instanceof Error ? error.message : String(error)
  }
}

onMounted(load)
</script>

<style scoped>
.target-cell {
  max-width: 360px;
  word-break: break-all;
  font-size: 13px;
}
</style>
