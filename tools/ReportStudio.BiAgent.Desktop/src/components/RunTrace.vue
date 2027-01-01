<template>
  <v-card variant="flat" border class="trace-card">
    <v-card-title class="d-flex align-center ga-2 text-caption font-weight-medium py-2">
      <v-icon size="16" icon="mdi-format-list-checks" />
      执行过程
      <v-chip size="x-small" variant="tonal">{{ run.steps.length }} 步</v-chip>
      <v-spacer />
      <span v-if="run.elapsedMs" class="muted">{{ formatDuration(run.elapsedMs) }} · {{ run.modelCalls }} 次模型调用</span>
    </v-card-title>
    <v-divider />
    <div class="trace-steps scroll-thin">
      <div v-for="step in run.steps" :key="step.index" class="trace-step">
        <v-icon
          size="16"
          :color="step.status === 'ok' ? 'success' : 'error'"
          :icon="step.status === 'ok' ? 'mdi-check-circle' : 'mdi-alert-circle'"
        />
        <div class="trace-body">
          <div class="trace-title">
            {{ step.title }} <span class="muted mono">{{ step.name }}</span>
          </div>
          <div v-if="step.summary" class="trace-summary" :class="{ 'trace-error': step.status !== 'ok' }">{{ step.summary }}</div>
        </div>
      </div>
      <div v-if="run.steps.length === 0" class="trace-empty muted">
        {{ run.status === 'awaiting_confirmation' ? '等待你确认报告计划…' : '模型正在思考与探索…' }}
      </div>
    </div>

    <template v-if="run.artifacts.length > 0">
      <v-divider />
      <div class="trace-artifacts">
        <span class="muted text-caption mr-2">已保存到工作区：</span>
        <v-chip
          v-for="(artifact, index) in run.artifacts"
          :key="index"
          size="x-small"
          variant="tonal"
          :color="artifact.action === 'saved' ? 'success' : 'error'"
          :title="artifact.message ?? ''"
        >
          {{ artifactKindLabel(artifact.kind) }} · {{ artifact.name }}
        </v-chip>
      </div>
    </template>
  </v-card>
</template>

<script setup lang="ts">
import type { RunRecord } from '../lib/types'
import { artifactKindLabel, formatDuration } from '../lib/format'

defineProps<{ run: RunRecord }>()
</script>

<style scoped>
.trace-card {
  background: #f8fafc;
}

.trace-steps {
  max-height: 260px;
  overflow-y: auto;
  padding: 8px 14px;
}

.trace-step {
  display: flex;
  align-items: flex-start;
  gap: 8px;
  padding: 4px 0;
}

.trace-body {
  min-width: 0;
  flex: 1;
}

.trace-title {
  font-size: 13px;
  font-weight: 500;
}

.trace-summary {
  font-size: 12px;
  color: #475569;
  word-break: break-word;
}

.trace-error {
  color: #b91c1c;
}

.trace-empty {
  font-size: 12px;
  padding: 6px 0;
}

.trace-artifacts {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 6px;
  padding: 8px 14px;
}
</style>
