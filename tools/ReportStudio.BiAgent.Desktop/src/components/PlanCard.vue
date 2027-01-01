<template>
  <v-card class="plan-card" variant="flat" border>
    <v-card-title class="d-flex align-center ga-2 text-subtitle-2 font-weight-bold">
      <v-icon color="warning" icon="mdi-clipboard-check-outline" />
      报告计划待确认
      <v-spacer />
      <v-chip size="small" variant="tonal" color="warning">需要你的确认</v-chip>
    </v-card-title>
    <v-divider />
    <v-card-text class="pt-3">
      <div class="plan-title">{{ plan.title }}</div>
      <div class="plan-meta">
        <span v-if="plan.period"><b>报告期：</b>{{ plan.period }}</span>
        <span v-if="plan.scope"><b>范围：</b>{{ plan.scope }}</span>
        <span v-if="plan.outputs?.length"><b>输出格式：</b>{{ plan.outputs.map(formatLabel).join(' / ') }}</span>
      </div>

      <div v-if="plan.dataSources?.length" class="plan-block">
        <div class="plan-label">数据来源</div>
        <ul>
          <li v-for="(item, index) in plan.dataSources" :key="index">{{ item }}</li>
        </ul>
      </div>

      <div v-if="plan.metrics?.length" class="plan-block">
        <div class="plan-label">核心指标与口径</div>
        <div v-for="(item, index) in plan.metrics" :key="index" class="plan-item">
          <b>{{ item.title }}</b><span v-if="item.detail">：{{ item.detail }}</span>
        </div>
      </div>

      <div v-if="plan.sections?.length" class="plan-block">
        <div class="plan-label">报告结构</div>
        <ol>
          <li v-for="(item, index) in plan.sections" :key="index">
            <b>{{ item.title }}</b><span v-if="item.detail"> — {{ item.detail }}</span>
          </li>
        </ol>
      </div>

      <div v-if="plan.assumptions?.length" class="plan-block">
        <div class="plan-label">默认假设</div>
        <ul>
          <li v-for="(item, index) in plan.assumptions" :key="index">{{ item }}</li>
        </ul>
      </div>

      <div v-if="plan.openQuestions?.length" class="plan-block">
        <div class="plan-label">待澄清问题</div>
        <ul>
          <li v-for="(item, index) in plan.openQuestions" :key="index">{{ item }}</li>
        </ul>
      </div>

      <v-textarea
        v-model="feedback"
        class="mt-3"
        rows="2"
        auto-grow
        label="修改意见（可选）"
        placeholder="例如：按渠道拆分、补充同比、只分析华东区"
        :disabled="!!busy"
      />
    </v-card-text>
    <v-card-actions class="px-4 pb-4">
      <v-btn color="primary" variant="flat" prepend-icon="mdi-check" :loading="busy === 'confirm'" :disabled="!!busy" @click="confirm">
        确认并继续
      </v-btn>
      <v-btn
        color="warning"
        variant="tonal"
        prepend-icon="mdi-pencil"
        :loading="busy === 'revise'"
        :disabled="!!busy || !feedback.trim()"
        @click="revise"
      >
        提交修改意见
      </v-btn>
      <v-spacer />
      <v-btn variant="text" color="error" prepend-icon="mdi-close" :disabled="!!busy" @click="$emit('cancel')">取消任务</v-btn>
    </v-card-actions>
  </v-card>
</template>

<script setup lang="ts">
import { ref, watch } from 'vue'
import type { ReportPlan } from '../lib/types'
import { formatLabel } from '../lib/format'

const props = defineProps<{ plan: ReportPlan; busy?: 'confirm' | 'revise' | '' }>()
const emit = defineEmits<{
  (e: 'confirm'): void
  (e: 'revise', feedback: string): void
  (e: 'cancel'): void
}>()

const feedback = ref('')
watch(
  () => props.plan,
  () => {
    feedback.value = ''
  },
)

function confirm() {
  emit('confirm')
}

function revise() {
  const text = feedback.value.trim()
  if (text) emit('revise', text)
}
</script>

<style scoped>
.plan-card {
  border-color: #fbbf24 !important;
  background: #fffbeb;
}

.plan-title {
  font-size: 16px;
  font-weight: 700;
  margin-bottom: 6px;
}

.plan-meta {
  display: flex;
  flex-direction: column;
  gap: 2px;
  font-size: 13px;
  color: #334155;
  margin-bottom: 8px;
}

.plan-block {
  margin-top: 10px;
  font-size: 13px;
  line-height: 1.65;
}

.plan-block ul,
.plan-block ol {
  margin: 4px 0 0;
  padding-left: 20px;
}

.plan-label {
  font-weight: 700;
  color: #92400e;
  font-size: 12px;
  letter-spacing: 0.02em;
  margin-bottom: 2px;
}

.plan-item {
  line-height: 1.6;
}
</style>
