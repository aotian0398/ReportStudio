<template>
  <div class="auth-page">
    <div class="auth-theme-tools">
      <LocaleSwitcher />
      <v-btn
        class="auth-theme-btn"
        variant="text"
        :icon="ui.isDark ? 'mdi-white-balance-sunny' : 'mdi-weather-night'"
        :title="ui.isDark ? t('切换到浅色模式') : t('切换到深色模式')"
        :aria-label="ui.isDark ? t('切换到浅色模式') : t('切换到深色模式')"
        @click="ui.toggleDark"
      />
      <v-btn
        class="auth-theme-btn"
        variant="text"
        icon="mdi-palette-outline"
        :title="t('主题设置')"
        :aria-label="t('主题设置')"
        @click="ui.themeDrawer = true"
      />
    </div>
    <div class="auth-shell">
      <aside class="auth-hero">
        <div class="auth-hero-top">
          <div class="auth-hero-brand">
            <div class="logo-mark">
              <v-icon icon="mdi-file-document-outline" size="21" />
            </div>
            <div>
              <div class="brand-name">ReportStudio</div>
              <div class="brand-sub">{{ t('报告工坊') }}</div>
            </div>
          </div>
        </div>

        <div class="auth-hero-main">
          <h1 class="auth-hero-title">{{ t('把数据，') }}<br />{{ t('变成专业报告') }}</h1>
          <p class="auth-hero-text">
            {{ t('连接 Excel 数据源，配置度量值与模板标签，一键生成可编辑的 Word、PDF、PPTX 与 HTML 报告。') }}
          </p>
          <ul class="auth-features">
            <li v-for="feature in features" :key="feature.text">
              <span class="feature-icon">
                <v-icon :icon="feature.icon" size="15" />
              </span>
              <span>{{ t(feature.text) }}</span>
            </li>
          </ul>
        </div>

        <div class="auth-hero-footer">{{ t('ReportStudio · 让数据报告更简单') }}</div>
        <div class="auth-orbit orbit-1" />
        <div class="auth-orbit orbit-2" />
      </aside>

      <section class="auth-panel">
        <div class="auth-panel-inner">
          <div class="auth-panel-head">
            <h2>{{ title }}</h2>
            <p>{{ subtitle }}</p>
          </div>
          <slot />
        </div>
      </section>
    </div>

    <SiteFooter />
  </div>
</template>

<script setup lang="ts">
import SiteFooter from './SiteFooter.vue'
import LocaleSwitcher from './LocaleSwitcher.vue'
import { useUiStore } from '../stores/ui'
import { useI18n } from '../i18n'

defineProps<{
  title: string
  subtitle: string
}>()

const ui = useUiStore()
const { t } = useI18n()

const features = [
  { icon: 'mdi-microsoft-excel', text: 'Excel / MySQL / SQLite，随时连接与预览' },
  { icon: 'mdi-chart-box-outline', text: '度量值与图表，自动计算与填充' },
  { icon: 'mdi-file-word-outline', text: 'Word 模板，一次配置反复生成' },
]
</script>
