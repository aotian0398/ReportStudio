<template>
  <v-select
    v-if="options.length"
    v-model="picked"
    :items="options"
    item-title="title"
    item-value="value"
    :label="t('插入参数')"
    density="compact"
    variant="outlined"
    hide-details
    class="param-picker"
    @update:model-value="onPick"
  />
</template>

<script setup lang="ts">
import { computed, ref } from 'vue'
import { useI18n } from '../i18n'

const props = defineProps<{ parameters?: any[]; project?: string }>()
const emit = defineEmits<{ (e: 'insert', token: string): void }>()
const { t } = useI18n()
const picked = ref<string | null>(null)

/// Only parameters of the same project are offered — SQL can only reference those.
const options = computed(() =>
  (props.parameters || [])
    .filter((parameter) => !props.project || (parameter.project || '默认项目') === props.project)
    .map((parameter) => ({ title: `${parameter.name} (${parameter.type})`, value: parameter.name })),
)

function onPick(value: string | null) {
  if (value) emit('insert', `{{p:${value}}}`)
  picked.value = null
}
</script>

<style scoped>
.param-picker {
  max-width: 210px;
}
</style>
