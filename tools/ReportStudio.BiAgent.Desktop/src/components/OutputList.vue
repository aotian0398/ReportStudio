<template>
  <div class="d-flex flex-wrap ga-2">
    <v-card v-for="file in outputs" :key="file.absolutePath" variant="flat" border class="output-card">
      <div class="d-flex align-center ga-3 pa-3">
        <v-icon
          size="28"
          :color="file.format === 'html' ? 'primary' : file.format === 'docx' ? 'blue-darken-2' : 'grey-darken-3'"
          :icon="iconFor(file.format)"
        />
        <div class="output-meta">
          <div class="font-weight-medium">{{ file.name }}</div>
          <div class="text-caption muted">{{ formatLabel(file.format) }} · {{ formatSize(file.size) }}</div>
        </div>
        <v-btn v-if="file.format === 'html'" size="small" variant="tonal" color="primary" prepend-icon="mdi-eye-outline" @click="$emit('preview', file)">
          预览
        </v-btn>
        <v-btn size="small" variant="tonal" prepend-icon="mdi-open-in-new" @click="openFile(file)">打开</v-btn>
        <v-btn
          size="small"
          variant="text"
          icon="mdi-folder-open-outline"
          :title="enterprise ? '企业模式下报告保存在服务端，下载后可查看' : '打开所在文件夹'"
          :disabled="!isTauri || enterprise"
          @click="api.revealLocalPath(file.absolutePath)"
        />
      </div>
    </v-card>
  </div>
</template>

<script setup lang="ts">
import { api, isTauri } from '../lib/api'
import { isEnterpriseMode } from '../lib/enterprise'
import type { RenderedFile } from '../lib/types'
import { formatLabel, formatSize } from '../lib/format'

const props = defineProps<{ runId: string; outputs: RenderedFile[] }>()
const enterprise = isEnterpriseMode()
defineEmits<{ (e: 'preview', file: RenderedFile): void }>()

function iconFor(format: string): string {
  if (format === 'html') return 'mdi-web'
  if (format === 'docx') return 'mdi-file-word-outline'
  if (format === 'pdf') return 'mdi-file-pdf-box'
  if (format === 'pptx') return 'mdi-file-powerpoint-outline'
  return 'mdi-file-outline'
}

async function openFile(file: RenderedFile) {
  if (await api.openLocalPath(file.absolutePath)) return
  // Enterprise mode and browser dev fallback: fetch through the authenticated endpoint.
  try {
    const blob = await api.runFileBlob(props.runId, file.name)
    // Enterprise desktop: save to a temp file and open with the system default application.
    if (await api.openReportInSystemApp(file.name, blob)) return
    const url = URL.createObjectURL(blob)
    if (file.format === 'html') {
      window.open(url, '_blank')
    } else {
      const anchor = document.createElement('a')
      anchor.href = url
      anchor.download = file.name
      document.body.appendChild(anchor)
      anchor.click()
      anchor.remove()
    }
    setTimeout(() => URL.revokeObjectURL(url), 10_000)
  } catch (error) {
    window.alert(error instanceof Error ? error.message : String(error))
  }
}
</script>

<style scoped>
.output-card {
  min-width: 420px;
  background: #ffffff;
}

.output-meta {
  min-width: 160px;
}
</style>
