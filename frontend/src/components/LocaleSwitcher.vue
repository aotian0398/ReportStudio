<template>
  <v-menu location="bottom end" offset="6">
    <template #activator="{ props }">
      <v-btn
        v-bind="props"
        class="locale-switch-btn"
        variant="text"
        :ripple="false"
        :title="t('切换语言')"
        :aria-label="t('切换语言')"
      >
        <v-icon icon="mdi-translate" size="18" />
        <span class="locale-switch-label">{{ localeMeta(locale).shortLabel }}</span>
      </v-btn>
    </template>
    <v-list density="compact" min-width="190">
      <v-list-subheader>{{ t('界面语言') }}</v-list-subheader>
      <v-list-item
        v-for="item in availableLocales"
        :key="item.code"
        :active="item.code === locale"
        @click="setLocale(item.code)"
      >
        <v-list-item-title>{{ item.name }}</v-list-item-title>
        <v-list-item-subtitle>{{ item.englishName }}</v-list-item-subtitle>
        <template #append>
          <v-icon v-if="item.code === locale" icon="mdi-check" size="16" />
        </template>
      </v-list-item>
    </v-list>
  </v-menu>
</template>

<script setup lang="ts">
import { useI18n } from '../i18n'

const { t, locale, setLocale, availableLocales, localeMeta } = useI18n()
</script>

<style scoped>
.locale-switch-btn {
  display: inline-flex;
  align-items: center;
  justify-content: center;
  gap: 4px;
  height: 34px;
  min-width: 0;
  padding: 0 8px;
  color: var(--rs-text-secondary) !important;
  border-radius: var(--rs-radius) !important;
  transition: background-color 0.18s ease, color 0.18s ease;
}

.locale-switch-btn:hover {
  color: var(--rs-primary) !important;
  background: var(--rs-primary-lighter) !important;
}

.locale-switch-label {
  font-size: 11px;
  font-weight: 600;
  line-height: 1;
  letter-spacing: 0.02em;
}
</style>
