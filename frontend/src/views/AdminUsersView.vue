<template>
  <div class="rs-page">
    <div class="rs-page-header">
      <div>
        <h1 class="rs-page-title">{{ $t('用户管理') }}</h1>
        <p class="rs-page-subtitle">{{ $t('管理平台账号、启用状态与密码重置。') }}</p>
      </div>
      <div class="rs-page-actions">
        <v-btn variant="outlined" prepend-icon="mdi-refresh" :loading="loading" @click="load">{{ $t('刷新') }}</v-btn>
      </div>
    </div>

    <v-row>
      <v-col v-for="card in statCards" :key="card.label" cols="12" sm="6" lg="3">
        <v-card class="rs-stat-card">
          <v-card-text>
            <div>
              <div class="stat-value">{{ card.value }}</div>
              <div class="stat-label">{{ card.label }}</div>
            </div>
            <div class="stat-icon" :style="{ background: card.bg, color: card.color }">
              <v-icon :icon="card.icon" size="23" />
            </div>
          </v-card-text>
        </v-card>
      </v-col>
    </v-row>

    <div class="rs-search-card">
      <div class="rs-search-row">
        <v-text-field
          v-model="keyword"
          :label="$t('搜索用户')"
          :placeholder="$t('邮箱、角色或租户')"
          density="compact"
          variant="outlined"
          hide-details
          clearable
          prepend-inner-icon="mdi-magnify"
          class="rs-search-input"
        />
        <v-select
          v-model="statusFilter"
          :items="statusOptions"
          :label="$t('账号状态')"
          density="compact"
          variant="outlined"
          hide-details
          prepend-inner-icon="mdi-account-check-outline"
          class="rs-filter-select"
        />
        <v-spacer />
        <span class="rs-count">{{ $t('共') }} <b>{{ filteredUsers.length }}</b> {{ $t('个用户') }}</span>
      </div>
    </div>

    <v-card class="rs-list-card">
      <v-card-title class="rs-table-toolbar">
        <span>{{ $t('用户列表') }}</span>
        <v-chip size="small" variant="tonal" color="primary">{{ $t('平台管理') }}</v-chip>
      </v-card-title>
      <v-card-text>
        <v-progress-linear v-if="loading" indeterminate color="primary" rounded />
        <v-alert v-else-if="err" type="error" variant="tonal" class="ma-4">{{ err }}</v-alert>
        <div v-else-if="!filteredUsers.length" class="rs-empty">
          <div class="rs-empty-icon">
            <v-icon icon="mdi-account-search-outline" size="30" />
          </div>
          <div class="rs-empty-title">{{ $t('没有匹配的用户') }}</div>
          <div class="rs-empty-text">{{ $t('尝试调整搜索关键字或账号状态。') }}</div>
        </div>
        <v-table v-else>
          <thead>
            <tr>
              <th style="min-width: 260px">{{ $t('用户') }}</th>
              <th style="width: 140px">{{ $t('角色') }}</th>
              <th style="width: 110px">{{ $t('状态') }}</th>
              <th style="width: 140px">{{ $t('默认租户') }}</th>
              <th style="width: 160px">{{ $t('创建时间') }}</th>
              <th style="width: 230px">{{ $t('操作') }}</th>
            </tr>
          </thead>
          <tbody>
            <tr v-for="u in filteredUsers" :key="u.id">
              <td>
                <div class="rs-name-cell">
                  <v-avatar size="32" :color="u.role === 'PlatformAdmin' ? 'deep-purple-lighten-4' : 'teal-lighten-4'">
                    <span class="text-caption font-weight-bold">{{ u.email.slice(0, 1).toUpperCase() }}</span>
                  </v-avatar>
                  <div style="min-width: 0">
                    <div class="name">{{ u.email }}</div>
                    <div class="sub"><span class="rs-code">{{ u.id }}</span></div>
                  </div>
                </div>
              </td>
              <td>
                <v-chip size="small" variant="tonal" :color="u.role === 'PlatformAdmin' ? 'purple' : 'blue'">
                  {{ u.role === 'PlatformAdmin' ? $t('平台管理员') : $t('普通用户') }}
                </v-chip>
              </td>
              <td>
                <v-chip size="small" variant="tonal" :color="u.isDisabled ? 'error' : 'success'">
                  {{ u.isDisabled ? $t('已禁用') : $t('启用') }}
                </v-chip>
              </td>
              <td class="text-medium-emphasis">{{ u.defaultTenantId || $t('暂无') }}</td>
              <td class="text-medium-emphasis text-no-wrap">{{ formatDateTime(u.createdAt) }}</td>
              <td>
                <div class="rs-row-actions">
                  <v-btn
                    size="small"
                    variant="text"
                    :prepend-icon="u.isDisabled ? 'mdi-account-check-outline' : 'mdi-account-cancel-outline'"
                    :loading="busyId === u.id"
                    @click="toggle(u)"
                  >
                    {{ u.isDisabled ? $t('启用账号') : $t('禁用') }}
                  </v-btn>
                  <v-btn
                    size="small"
                    variant="text"
                    prepend-icon="mdi-lock-reset"
                    :loading="busyId === u.id"
                    @click="openReset(u)"
                  > {{ $t('重置密码') }} </v-btn>
                </div>
              </td>
            </tr>
          </tbody>
        </v-table>
      </v-card-text>
    </v-card>

    <v-dialog v-model="resetDialog" max-width="480">
      <v-card>
        <v-card-title>
          <div class="dialog-title-row">
            <div> {{ $t('重置密码') }} <div class="dialog-subtitle">{{ resetTarget?.email }}</div>
            </div>
            <v-btn variant="text" icon="mdi-close" size="small" @click="resetDialog = false" />
          </div>
        </v-card-title>
        <v-card-text>
          <template v-if="!resetResult">
            <v-text-field
              v-model="newPassword"
              :label="$t('新密码（留空则自动生成）')"
              :placeholder="$t('至少 6 位')"
              prepend-inner-icon="mdi-lock-outline"
              :hint="$t('留空时系统会生成一个临时密码，仅在本次窗口中显示。')"
              persistent-hint
              class="mb-3"
            />
            <v-alert v-if="resetError" type="error" variant="tonal" density="compact">{{ resetError }}</v-alert>
          </template>
          <template v-else>
            <v-alert type="success" variant="tonal" class="mb-3">{{ $t('密码已重置，请及时复制并告知用户。') }}</v-alert>
            <div class="rs-subpanel d-flex align-center justify-space-between ga-3">
              <div>
                <div class="text-caption rs-muted">{{ $t('新密码') }}</div>
                <div class="font-mono text-body-1 font-weight-medium">{{ resetResult.password }}</div>
              </div>
              <v-btn size="small" variant="outlined" prepend-icon="mdi-content-copy" @click="copyPassword">{{ $t('复制') }}</v-btn>
            </div>
            <div v-if="resetResult.note" class="text-caption rs-muted mt-2">{{ resetResult.note }}</div>
          </template>
        </v-card-text>
        <v-card-actions>
          <v-spacer />
          <v-btn variant="text" @click="resetDialog = false">{{ resetResult ? $t('关闭') : $t('取消') }}</v-btn>
          <v-btn v-if="!resetResult" color="primary" :loading="resetting" prepend-icon="mdi-lock-reset" @click="submitReset"> {{ $t('确认重置') }} </v-btn>
        </v-card-actions>
      </v-card>
    </v-dialog>
  </div>
</template>

<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import { apiFetch } from '../lib/api'
import { formatDateTime } from '../lib/format'
import { t } from '../i18n'

type UserRow = {
  id: string
  email: string
  role: string
  isDisabled: boolean
  createdAt: string
  defaultTenantId?: string | null
}

const users = ref<UserRow[]>([])
const loading = ref(false)
const busyId = ref<string | null>(null)
const err = ref('')
const keyword = ref('')
const statusFilter = ref('all')

const statusOptions = computed(() => [
  { title: t('全部状态'), value: 'all' },
  { title: t('启用'), value: 'enabled' },
  { title: t('已禁用'), value: 'disabled' },
])

const resetDialog = ref(false)
const resetTarget = ref<UserRow | null>(null)
const newPassword = ref('')
const resetting = ref(false)
const resetError = ref('')
const resetResult = ref<{ password: string; note?: string } | null>(null)

const statCards = computed(() => [
  {
    label: t('全部用户'),
    value: users.value.length,
    icon: 'mdi-account-group-outline',
    color: '#009688',
    bg: 'rgba(0, 150, 136, 0.11)',
  },
  {
    label: t('平台管理员'),
    value: users.value.filter((u) => u.role === 'PlatformAdmin').length,
    icon: 'mdi-shield-account-outline',
    color: '#7c4dff',
    bg: 'rgba(124, 77, 255, 0.11)',
  },
  {
    label: t('启用账号'),
    value: users.value.filter((u) => !u.isDisabled).length,
    icon: 'mdi-account-check-outline',
    color: '#67c23a',
    bg: 'rgba(103, 194, 58, 0.11)',
  },
  {
    label: t('已禁用'),
    value: users.value.filter((u) => u.isDisabled).length,
    icon: 'mdi-account-cancel-outline',
    color: '#f56c6c',
    bg: 'rgba(245, 108, 108, 0.1)',
  },
])

const filteredUsers = computed(() => {
  let items = users.value
  if (statusFilter.value === 'enabled') items = items.filter((u) => !u.isDisabled)
  if (statusFilter.value === 'disabled') items = items.filter((u) => u.isDisabled)
  const query = keyword.value.trim().toLowerCase()
  if (query) {
    items = items.filter((u) =>
      [u.email, u.role, u.defaultTenantId, u.id].some((value) =>
        String(value || '').toLowerCase().includes(query),
      ),
    )
  }
  return items
})

async function load() {
  loading.value = true
  err.value = ''
  try {
    users.value = await apiFetch<UserRow[]>('/api/admin/users')
  } catch (e: any) {
    err.value = e?.message || t('加载失败')
  } finally {
    loading.value = false
  }
}

async function toggle(u: UserRow) {
  err.value = ''
  busyId.value = u.id
  try {
    const url = u.isDisabled ? `/api/admin/users/${u.id}/enable` : `/api/admin/users/${u.id}/disable`
    await apiFetch(url, { method: 'POST' })
    await load()
  } catch (e: any) {
    err.value = e?.message || t('操作失败')
  } finally {
    busyId.value = null
  }
}

function openReset(u: UserRow) {
  resetTarget.value = u
  newPassword.value = ''
  resetError.value = ''
  resetResult.value = null
  resetDialog.value = true
}

async function submitReset() {
  if (!resetTarget.value) return
  resetError.value = ''
  resetting.value = true
  try {
    const body = newPassword.value.trim() ? { password: newPassword.value.trim() } : {}
    resetResult.value = await apiFetch<{ password: string; note?: string }>(
      `/api/admin/users/${resetTarget.value.id}/reset-password`,
      {
        method: 'POST',
        body: JSON.stringify(body),
      },
    )
    await load()
  } catch (e: any) {
    resetError.value = e?.message || t('重置失败')
  } finally {
    resetting.value = false
  }
}

function copyPassword() {
  if (!resetResult.value) return
  navigator.clipboard
    ?.writeText(resetResult.value.password)
    .then(() => alert(t('密码已复制')))
    .catch(() => alert(t('复制失败，请手动复制')))
}

onMounted(load)
</script>
