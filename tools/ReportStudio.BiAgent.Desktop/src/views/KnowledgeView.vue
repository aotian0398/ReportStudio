<template>
  <div class="page">
    <div class="page-header">
      <div>
        <h1 class="page-title">知识库</h1>
        <div class="page-desc">
          {{
            enterprise
              ? '企业知识库（租户共享）：上传业务口径、指标定义、统计规范和说明文档；所有成员生成报告时都会检索这里。'
              : '放入业务口径、指标定义、统计规范和说明文档；Agent 生成报告前会先检索这里，并结合向量语义检索理解你的业务。'
          }}
        </div>
      </div>
      <div class="d-flex align-center ga-2 flex-wrap">
        <v-btn variant="tonal" prepend-icon="mdi-file-plus-outline" :disabled="busy" @click="addFiles">添加文件</v-btn>
        <v-btn variant="tonal" prepend-icon="mdi-folder-plus-outline" :disabled="busy" @click="addFolder">添加文件夹</v-btn>
        <v-btn color="primary" variant="flat" prepend-icon="mdi-refresh" :loading="busy" @click="reindex(false)">重建索引</v-btn>
      </div>
    </div>

    <v-alert v-if="errorText" type="error" variant="tonal" density="compact" class="mb-3 closable" @click:close="errorText = ''">{{ errorText }}</v-alert>
    <v-alert v-if="notice" type="success" variant="tonal" density="compact" class="mb-3 closable" @click:close="notice = ''">{{ notice }}</v-alert>

    <div class="stats-grid mb-4">
      <v-card variant="flat" border class="stat-card">
        <v-card-text>
          <div class="stat-label">已索引文档</div>
          <div class="stat-value">{{ status.totalDocuments }}</div>
          <div class="text-caption muted">工作中，每次任务前自动增量同步</div>
        </v-card-text>
      </v-card>
      <v-card variant="flat" border class="stat-card">
        <v-card-text>
          <div class="stat-label">文本分块</div>
          <div class="stat-value">{{ status.totalChunks }}</div>
          <div class="text-caption muted">按标题与段落切分，约 1100 字/块</div>
        </v-card-text>
      </v-card>
      <v-card variant="flat" border class="stat-card">
        <v-card-text>
          <div class="stat-label">已向量化分块</div>
          <div class="stat-value">{{ status.embeddedChunks }}<span class="stat-total"> / {{ status.totalChunks }}</span></div>
          <div class="text-caption muted">关键词 BM25 + 向量余弦混合检索（RRF 融合）</div>
        </v-card-text>
      </v-card>
      <v-card variant="flat" border class="stat-card">
        <v-card-text>
          <div class="stat-label">语义检索（Embedding）</div>
          <div v-if="status.embeddingConfigured" class="d-flex align-center ga-2 mt-1">
            <v-icon color="success" icon="mdi-check-decagram-outline" />
            <span class="font-weight-medium text-truncate">{{ status.embeddingModel }}</span>
          </div>
          <div v-else class="d-flex align-center ga-2 mt-1">
            <v-icon color="warning" icon="mdi-alert-outline" />
            <span>未配置，仅关键词检索</span>
          </div>
          <router-link v-if="!status.embeddingConfigured" to="/settings" class="text-caption text-primary">去设置 Embedding 模型 →</router-link>
        </v-card-text>
      </v-card>
    </div>

    <v-card v-if="status.indexing" variant="flat" border class="mb-4 pa-4">
      <div class="d-flex align-center ga-2 mb-2">
        <v-progress-circular indeterminate size="16" width="2" color="primary" />
        <span class="font-weight-medium">{{ phaseLabel(status.phase) }}</span>
        <span class="muted text-caption">{{ status.progress }}%</span>
        <v-spacer />
        <span v-if="status.currentFile" class="mono muted text-caption text-truncate">{{ status.currentFile }}</span>
      </div>
      <v-progress-linear :model-value="status.progress" color="primary" height="6" rounded />
    </v-card>

    <v-alert v-if="status.lastError" type="warning" variant="tonal" density="compact" class="mb-3">
      {{ status.lastError }}
    </v-alert>

    <v-alert type="info" variant="tonal" density="compact" border="start" class="mb-4">
      支持 Markdown / 文本 / CSV / HTML / Word(docx) / Excel(xlsx、xlsm) / PowerPoint(pptx)，暂不支持 PDF。
      <template v-if="enterprise">
        选中的文件会以 multipart 形式上传到企业服务器，由服务端查重、抽取与后台索引；Embedding 未配置时会自动降级为关键词检索。
      </template>
      <template v-else>
        加入知识库的文件会复制到工作区
        <span class="mono">knowledge/</span> 目录；Embedding 未配置或服务不可用时会自动降级为关键词检索。
      </template>
    </v-alert>

    <v-card variant="flat" border>
      <v-card-title class="d-flex align-center ga-2 text-subtitle-2">
        <v-icon icon="mdi-file-document-multiple-outline" /> 已索引文档
        <v-spacer />
        <v-btn size="small" variant="text" prepend-icon="mdi-lightning-bolt-outline" :disabled="busy" @click="reindex(true)">强制重建（忽略缓存）</v-btn>
      </v-card-title>
      <v-table hover density="compact">
        <thead>
          <tr>
            <th>文档</th>
            <th>分块</th>
            <th>向量</th>
            <th>更新时间</th>
            <th class="text-right">操作</th>
          </tr>
        </thead>
        <tbody>
          <tr v-for="doc in documents" :key="doc.path">
            <td>
              <div class="font-weight-medium">{{ doc.title }}</div>
              <div class="text-caption muted mono">{{ doc.path }} · {{ formatSize(doc.size) }}</div>
              <div v-if="doc.error" class="text-caption text-error">解析失败：{{ doc.error }}</div>
            </td>
            <td>{{ doc.chunks }}</td>
            <td>
              <v-chip size="x-small" variant="tonal" :color="doc.embedded ? 'success' : 'grey'">{{ doc.embedded ? '已向量化' : '未向量化' }}</v-chip>
            </td>
            <td class="text-caption muted text-no-wrap">{{ formatTime(doc.updatedAt) }}</td>
            <td class="text-right">
              <v-btn size="small" variant="text" color="error" @click="removeDocument(doc)">删除</v-btn>
            </td>
          </tr>
          <tr v-if="documents.length === 0">
            <td colspan="5" class="text-center muted py-8">
              知识库还是空的。点击「添加文件」放入业务口径、指标定义或报告规范文档，Agent 在写报告前会先检索这里。
            </td>
          </tr>
        </tbody>
      </v-table>
    </v-card>
  </div>
</template>

<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref } from 'vue'
import { api } from '../lib/api'
import { isEnterpriseMode } from '../lib/enterprise'
import type { KnowledgeDocument, KnowledgeStatus, KnowledgeView } from '../lib/types'
import { formatSize, formatTime } from '../lib/format'

const enterprise = computed(() => isEnterpriseMode())
const view = ref<KnowledgeView | null>(null)
const errorText = ref('')
const notice = ref('')
const busy = ref(false)
let timer: number | null = null
let loading = false

const status = computed<KnowledgeStatus>(() =>
  view.value?.status ?? {
    indexing: false, phase: 'idle', currentFile: null, progress: 0, totalDocuments: 0, totalChunks: 0,
    embeddedChunks: 0, embeddingConfigured: false, embeddingModel: '', lastIndexedAt: null, lastError: null,
  },
)
const documents = computed<KnowledgeDocument[]>(() => view.value?.documents ?? [])

function phaseLabel(phase: string): string {
  switch (phase) {
    case 'extracting': return '正在抽取与分块'
    case 'embedding': return '正在生成向量（Embedding）'
    case 'done': return '索引完成'
    case 'failed': return '索引失败'
    case 'cancelled': return '索引已取消'
    default: return '索引中'
  }
}

async function load(silent = false) {
  if (loading) return
  loading = true
  try {
    view.value = await api.knowledge()
    if (!silent) errorText.value = ''
  } catch (error) {
    if (!silent) errorText.value = error instanceof Error ? error.message : String(error)
  } finally {
    loading = false
  }
}

async function addFiles() {
  const paths = await api.pickKnowledgePaths(false)
  if (paths.length === 0) return
  await addPaths(paths)
}

async function addFolder() {
  const paths = await api.pickKnowledgePaths(true)
  if (paths.length === 0) return
  await addPaths(paths)
}

async function collectEnterpriseFiles(paths: string[]): Promise<string[]> {
  const files: string[] = []
  for (const path of paths) {
    files.push(...(await api.expandKnowledgePaths(path)))
  }
  return files
}

async function addPaths(paths: string[]) {
  busy.value = true
  errorText.value = ''
  notice.value = ''
  try {
    if (enterprise.value) {
      // Enterprise mode: files cannot be referenced by server-side path; expand folders and upload.
      const files = await collectEnterpriseFiles(paths)
      if (files.length === 0) {
        notice.value = '没有找到受支持的文件（支持 md / txt / csv / html / docx / xlsx / pptx）。'
        return
      }
      notice.value = `正在上传 ${files.length} 个文件到企业服务器…`
      const result = await api.uploadKnowledgeFiles(files)
      notice.value = result.count > 0
        ? `已上传 ${result.count} 个文件，服务端正在后台建立索引…`
        : '没有新增任何文件（可能已存在或格式不受支持）。'
    } else {
      const result = await api.addKnowledgeFiles(paths)
      notice.value = result.count > 0
        ? `已加入 ${result.count} 个文件，正在后台建立索引…`
        : '没有复制任何受支持的文件（支持 md / txt / csv / html / docx / xlsx / pptx）。'
    }
    await load(true)
  } catch (error) {
    errorText.value = error instanceof Error ? error.message : String(error)
  } finally {
    busy.value = false
  }
}

async function reindex(force: boolean) {
  busy.value = true
  errorText.value = ''
  notice.value = ''
  try {
    await api.reindexKnowledge(force)
    notice.value = force ? '已开始强制重建索引（将重新抽取并生成全部向量）…' : '已开始增量重建索引…'
    await load(true)
  } catch (error) {
    errorText.value = error instanceof Error ? error.message : String(error)
  } finally {
    busy.value = false
  }
}

async function removeDocument(doc: KnowledgeDocument) {
  const hint = enterprise.value ? '对应文档会从企业知识库及其索引中移除。' : '对应文件会从工作区 knowledge/ 目录删除。'
  if (!window.confirm(`从知识库移除「${doc.path}」？\n${hint}`)) return
  errorText.value = ''
  try {
    await api.deleteKnowledgeDocument(doc.path)
    notice.value = `已删除「${doc.path}」`
    await load(true)
  } catch (error) {
    errorText.value = error instanceof Error ? error.message : String(error)
  }
}

onMounted(() => {
  void load()
  timer = window.setInterval(() => void load(true), 2000)
})

onBeforeUnmount(() => {
  if (timer !== null) window.clearInterval(timer)
})
</script>

<style scoped>
.stats-grid {
  display: grid;
  grid-template-columns: repeat(auto-fit, minmax(220px, 1fr));
  gap: 14px;
}

.stat-card {
  background: #fff;
}

.stat-label {
  font-size: 12px;
  color: #64748b;
  margin-bottom: 4px;
}

.stat-value {
  font-size: 26px;
  font-weight: 700;
  line-height: 1.2;
}

.stat-total {
  font-size: 14px;
  font-weight: 500;
  color: #94a3b8;
}
</style>
