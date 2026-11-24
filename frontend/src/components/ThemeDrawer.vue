<template>
  <v-navigation-drawer v-model="open" location="right" temporary :width="332" class="theme-drawer">
    <div class="theme-drawer-head">
      <div>
        <div class="theme-drawer-title">主题设置</div>
        <div class="theme-drawer-sub">切换明暗模式与界面主题色</div>
      </div>
      <v-btn variant="text" icon="mdi-close" size="small" aria-label="关闭主题设置" @click="open = false" />
    </div>

    <div class="theme-drawer-body">
      <div class="theme-section-title">主题模式</div>
      <div class="theme-mode-grid">
        <button
          v-for="option in modeOptions"
          :key="option.value"
          type="button"
          class="theme-mode-card"
          :class="{ 'is-active': ui.mode === option.value }"
          @click="ui.setMode(option.value)"
        >
          <v-icon :icon="option.icon" size="19" />
          <span>{{ option.label }}</span>
        </button>
      </div>
      <div v-if="ui.mode === 'system'" class="theme-system-hint">
        当前系统为{{ ui.systemDark ? '深色' : '浅色' }}模式。
      </div>

      <div class="theme-section-head">
        <div class="theme-section-title">主题色</div>
        <span class="theme-color-value">{{ ui.primary.toUpperCase() }}</span>
      </div>
      <div class="theme-swatch-grid">
        <button
          v-for="preset in themePresets"
          :key="preset.value"
          type="button"
          class="theme-swatch"
          :class="{ 'is-active': ui.primary.toLowerCase() === preset.value.toLowerCase() }"
          :style="{ '--swatch-color': preset.value }"
          :title="preset.name"
          :aria-label="`使用${preset.name}主题`"
          @click="ui.setPrimary(preset.value)"
        >
          <v-icon v-if="ui.primary.toLowerCase() === preset.value.toLowerCase()" icon="mdi-check" size="16" />
        </button>
      </div>

      <div class="theme-preview">
        <div class="theme-preview-title">效果预览</div>
        <div class="theme-preview-row">
          <v-btn color="primary" size="small">主要按钮</v-btn>
          <v-btn variant="outlined" size="small">次要按钮</v-btn>
        </div>
        <div class="theme-preview-row">
          <v-chip color="primary" variant="tonal" size="small">标签</v-chip>
          <v-chip color="success" variant="tonal" size="small">成功</v-chip>
          <v-chip color="warning" variant="tonal" size="small">警告</v-chip>
        </div>
        <v-progress-linear :model-value="68" color="primary" rounded class="mt-1" />
      </div>

      <div class="theme-drawer-tip">
        <v-icon icon="mdi-lightbulb-on-outline" size="15" />
        <span>主题偏好会保存在当前浏览器中。</span>
      </div>

      <v-btn block variant="outlined" prepend-icon="mdi-restore" @click="ui.reset">恢复默认主题</v-btn>
    </div>
  </v-navigation-drawer>
</template>

<script setup lang="ts">
import { useUiStore } from '../stores/ui'
import { themePresets, type ThemeMode } from '../lib/theme'

const open = defineModel<boolean>({ default: false })
const ui = useUiStore()

const modeOptions: Array<{ label: string; value: ThemeMode; icon: string }> = [
  { label: '浅色', value: 'light', icon: 'mdi-white-balance-sunny' },
  { label: '深色', value: 'dark', icon: 'mdi-weather-night' },
  { label: '跟随系统', value: 'system', icon: 'mdi-laptop' },
]
</script>
