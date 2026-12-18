<template>
  <v-navigation-drawer v-model="open" location="right" temporary :width="332" class="theme-drawer">
    <div class="theme-drawer-head">
      <div>
        <div class="theme-drawer-title">{{ t('主题设置') }}</div>
        <div class="theme-drawer-sub">{{ t('切换明暗模式与界面主题色') }}</div>
      </div>
      <v-btn variant="text" icon="mdi-close" size="small" :aria-label="t('关闭主题设置')" @click="open = false" />
    </div>

    <div class="theme-drawer-body">
      <div class="theme-section-title">{{ t('主题模式') }}</div>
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
          <span>{{ t(option.label) }}</span>
        </button>
      </div>
      <div v-if="ui.mode === 'system'" class="theme-system-hint">
        {{ t('当前系统为{mode}模式。', { mode: t(ui.systemDark ? '深色' : '浅色') }) }}
      </div>

      <div class="theme-section-title">{{ t('界面语言') }}</div>
      <div class="theme-mode-grid theme-locale-grid">
        <button
          v-for="item in availableLocales"
          :key="item.code"
          type="button"
          class="theme-mode-card"
          :class="{ 'is-active': item.code === locale }"
          :title="item.englishName"
          :aria-label="item.name"
          @click="setLocale(item.code)"
        >
          <v-icon icon="mdi-translate" size="19" />
          <span>{{ item.name }}</span>
        </button>
      </div>

      <div class="theme-section-head">
        <div class="theme-section-title">{{ t('主题色') }}</div>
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
          :title="t(preset.name)"
          :aria-label="t('使用{name}主题', { name: t(preset.name) })"
          @click="ui.setPrimary(preset.value)"
        >
          <v-icon v-if="ui.primary.toLowerCase() === preset.value.toLowerCase()" icon="mdi-check" size="16" />
        </button>
      </div>

      <div class="theme-preview">
        <div class="theme-preview-title">{{ t('效果预览') }}</div>
        <div class="theme-preview-row">
          <v-btn color="primary" size="small">{{ t('主要按钮') }}</v-btn>
          <v-btn variant="outlined" size="small">{{ t('次要按钮') }}</v-btn>
        </div>
        <div class="theme-preview-row">
          <v-chip color="primary" variant="tonal" size="small">{{ t('标签') }}</v-chip>
          <v-chip color="success" variant="tonal" size="small">{{ t('成功') }}</v-chip>
          <v-chip color="warning" variant="tonal" size="small">{{ t('警告') }}</v-chip>
        </div>
        <v-progress-linear :model-value="68" color="primary" rounded class="mt-1" />
      </div>

      <div class="theme-drawer-tip">
        <v-icon icon="mdi-lightbulb-on-outline" size="15" />
        <span>{{ t('主题偏好会保存在当前浏览器中。') }}</span>
      </div>

      <v-btn block variant="outlined" prepend-icon="mdi-restore" @click="ui.reset">{{ t('恢复默认主题') }}</v-btn>
    </div>
  </v-navigation-drawer>
</template>

<script setup lang="ts">
import { useUiStore } from '../stores/ui'
import { themePresets, type ThemeMode } from '../lib/theme'
import { useI18n } from '../i18n'

const open = defineModel<boolean>({ default: false })
const ui = useUiStore()
const { t, locale, setLocale, availableLocales } = useI18n()

const modeOptions: Array<{ label: string; value: ThemeMode; icon: string }> = [
  { label: '浅色', value: 'light', icon: 'mdi-white-balance-sunny' },
  { label: '深色', value: 'dark', icon: 'mdi-weather-night' },
  { label: '跟随系统', value: 'system', icon: 'mdi-laptop' },
]
</script>
