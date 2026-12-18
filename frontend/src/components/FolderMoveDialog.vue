<template>
  <v-dialog :model-value="modelValue" max-width="460" @update:model-value="emit('update:modelValue', $event)">
    <v-card>
      <v-card-title>{{ t('移动到文件夹') }}</v-card-title>
      <v-card-text>
        <div class="text-caption rs-muted mb-3">
          {{ itemName }} · {{ t('所属项目「{project}」', { project: itemProject }) }}
        </div>
        <v-combobox
          v-model="folder"
          :items="folders"
          :label="t('文件夹')"
          :placeholder="t('选择已有文件夹，或输入新名称')"
          density="compact"
          variant="outlined"
          hide-details
          clearable
          autofocus
        />
        <div class="text-caption rs-muted mt-2">
          {{ t('留空表示「未分类」。文件夹只是分组标签，不会移动数据本身。') }}
        </div>
        <div v-if="folder" class="text-caption rs-muted mt-1">
          {{ t('目标：{folder}', { folder: '' }) }}<b>{{ folder }}</b>
        </div>
      </v-card-text>
      <v-card-actions>
        <v-btn v-if="itemFolder" variant="text" @click="move(null)">{{ t('移出文件夹') }}</v-btn>
        <v-spacer />
        <v-btn variant="text" @click="emit('update:modelValue', false)">{{ t('取消') }}</v-btn>
        <v-btn color="primary" @click="move(folder || null)">{{ t('确定') }}</v-btn>
      </v-card-actions>
    </v-card>
  </v-dialog>
</template>

<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { moveToFolder, NO_FOLDER_LABEL } from '../lib/folders'
import { useI18n } from '../i18n'

const props = defineProps<{
  modelValue: boolean
  kind: string
  item: any
  folders: string[]
  /** Where to send the user after a successful move (optional). */
  emitReload?: boolean
}>()

const emit = defineEmits<{
  'update:modelValue': [value: boolean]
  moved: [folder: string]
}>()

const { t } = useI18n()
const folder = ref('')

const itemName = computed(() => String(props.item?.name || props.item?.id || ''))
const itemProject = computed(() => String(props.item?.project || '默认项目'))
const itemFolder = computed(() => String(props.item?.folder || ''))

watch(
  () => props.modelValue,
  (open) => {
    if (open) folder.value = itemFolder.value
  },
)

async function move(target: string | null) {
  if (!props.item?.id) return
  const ok = await moveToFolder(props.kind, props.item.id, target)
  if (!ok) return
  emit('update:modelValue', false)
  emit('moved', target || '')
}

/// Keeps the "未分类" label out of the combobox list.
void NO_FOLDER_LABEL
</script>
