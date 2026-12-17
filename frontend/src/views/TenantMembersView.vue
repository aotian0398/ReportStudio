<template>
  <div class="rs-page">
    <div class="rs-page-header">
      <div>
        <h1 class="rs-page-title">租户成员</h1>
        <p class="rs-page-subtitle">管理当前租户的成员；不同租户的数据完全隔离。</p>
      </div>
      <div class="rs-page-actions">
        <v-btn variant="outlined" prepend-icon="mdi-refresh" :loading="loading" @click="load">刷新</v-btn>
        <v-btn v-if="info?.canManage" color="primary" prepend-icon="mdi-account-plus" @click="openInvite">
          邀请成员
        </v-btn>
      </div>
    </div>

    <v-progress-linear v-if="loading" indeterminate color="primary" rounded />

    <v-alert v-else-if="error" type="error" variant="tonal" class="ma-4">{{ error }}</v-alert>

    <template v-else-if="info">
      <v-card class="tenant-card" variant="outlined">
        <v-card-text>
          <div class="tenant-head">
            <div>
              <div class="tenant-title">{{ info.name }}</div>
              <div class="tenant-sub">
                租户 ID：{{ info.id }}，创建于 {{ formatDateTime(info.createdAt) }}，
                我的角色：{{ info.role === 'Owner' ? '所有者' : '成员' }}
              </div>
            </div>
            <v-btn v-if="info.canManage" variant="outlined" prepend-icon="mdi-pencil-outline" @click="openRename">
              重命名
            </v-btn>
          </div>
        </v-card-text>
      </v-card>

      <v-card variant="outlined">
        <v-card-title class="member-title">
          成员
          <v-chip size="x-small" variant="tonal" color="primary">{{ info.seats }} 人</v-chip>
        </v-card-title>
        <v-card-text>
          <v-table density="compact">
            <thead>
              <tr>
                <th>邮箱</th>
                <th style="width: 140px">角色</th>
                <th style="width: 160px">加入时间</th>
                <th style="width: 90px"></th>
              </tr>
            </thead>
            <tbody>
              <tr v-for="member in info.members" :key="member.userId">
                <td>
                  <div class="member-email">
                    {{ member.email }}
                    <v-chip v-if="member.isSelf" size="x-small" variant="text" color="primary">你</v-chip>
                  </div>
                </td>
                <td>
                  <v-select
                    v-if="info.canManage"
                    :model-value="member.role"
                    :items="roleOptions"
                    density="compact"
                    variant="outlined"
                    hide-details
                    style="max-width: 120px"
                    @update:model-value="(value) => changeRole(member, value)"
                  />
                  <v-chip v-else size="small" variant="tonal">
                    {{ member.role === 'Owner' ? '所有者' : '成员' }}
                  </v-chip>
                </td>
                <td class="text-caption">{{ formatDateTime(member.createdAt) }}</td>
                <td class="text-right">
                  <v-btn
                    v-if="info.canManage"
                    size="small"
                    variant="text"
                    color="error"
                    icon="mdi-account-remove-outline"
                    title="移除成员"
                    @click="removeMember(member)"
                  />
                </td>
              </tr>
              <tr v-if="!info.members.length">
                <td colspan="4" class="text-center text-caption text-medium-emphasis py-6">暂无成员</td>
              </tr>
            </tbody>
          </v-table>

          <v-alert type="info" variant="tonal" density="compact" class="mt-4">
            邀请使用“已注册邮箱”。对方需要先在本系统注册账号，加入后登录，在顶部租户菜单中即可切换到本租户。
          </v-alert>
        </v-card-text>
      </v-card>
    </template>

    <v-dialog v-model="inviteOpen" max-width="520" persistent>
      <v-card>
        <v-card-title>邀请成员</v-card-title>
        <v-card-text>
          <v-text-field
            v-model="inviteEmail"
            label="对方注册邮箱"
            type="email"
            autofocus
            class="mb-3"
            @keyup.enter="invite"
          />
          <v-select v-model="inviteRole" :items="roleOptions" label="角色" />
          <div class="text-caption rs-muted">
            所有者可以管理成员与租户设置；成员可以查看和编辑该租户的全部数据。
          </div>
          <v-alert v-if="dialogError" type="error" variant="tonal" density="compact" class="mt-3">
            {{ dialogError }}
          </v-alert>
        </v-card-text>
        <v-card-actions>
          <v-spacer />
          <v-btn variant="text" @click="inviteOpen = false">取消</v-btn>
          <v-btn color="primary" :loading="saving" @click="invite">添加</v-btn>
        </v-card-actions>
      </v-card>
    </v-dialog>

    <v-dialog v-model="renameOpen" max-width="480" persistent>
      <v-card>
        <v-card-title>重命名租户</v-card-title>
        <v-card-text>
          <v-text-field v-model="tenantName" label="租户名称" autofocus @keyup.enter="rename" />
          <v-alert v-if="dialogError" type="error" variant="tonal" density="compact" class="mt-3">
            {{ dialogError }}
          </v-alert>
        </v-card-text>
        <v-card-actions>
          <v-spacer />
          <v-btn variant="text" @click="renameOpen = false">取消</v-btn>
          <v-btn color="primary" :loading="saving" @click="rename">保存</v-btn>
        </v-card-actions>
      </v-card>
    </v-dialog>

    <v-snackbar v-model="snack" :timeout="2600">{{ snackText }}</v-snackbar>
  </div>
</template>

<script setup lang="ts">
import { onMounted, ref } from 'vue'
import { apiFetch } from '../lib/api'
import { formatDateTime } from '../lib/format'
import { useAuthStore } from '../stores/auth'

const auth = useAuthStore()
const loading = ref(true)
const saving = ref(false)
const error = ref('')
const info = ref<any>(null)
const inviteOpen = ref(false)
const renameOpen = ref(false)
const dialogError = ref('')
const inviteEmail = ref('')
const inviteRole = ref('Member')
const tenantName = ref('')
const snack = ref(false)
const snackText = ref('')

const roleOptions = [
  { title: '所有者', value: 'Owner' },
  { title: '成员', value: 'Member' },
]

async function load() {
  loading.value = true
  error.value = ''
  try {
    info.value = await apiFetch<any>('/api/tenant')
  } catch (e: any) {
    error.value = e?.message || '加载失败'
  } finally {
    loading.value = false
  }
}

function notify(text: string) {
  snackText.value = text
  snack.value = true
}

function openInvite() {
  dialogError.value = ''
  inviteEmail.value = ''
  inviteRole.value = 'Member'
  inviteOpen.value = true
}

async function invite() {
  if (!inviteEmail.value.trim()) {
    dialogError.value = '请填写对方注册邮箱'
    return
  }
  saving.value = true
  dialogError.value = ''
  try {
    await apiFetch('/api/tenant/members', {
      method: 'POST',
      body: JSON.stringify({ email: inviteEmail.value.trim(), role: inviteRole.value }),
    })
    inviteOpen.value = false
    notify('已添加成员，对方登录后可在顶部切换租户')
    await load()
    await auth.fetchMe(true)
  } catch (e: any) {
    dialogError.value = e?.message || '添加失败'
  } finally {
    saving.value = false
  }
}

async function changeRole(member: any, role: string) {
  if (!role || role === member.role) return
  try {
    await apiFetch(`/api/tenant/members/${encodeURIComponent(member.userId)}/role`, {
      method: 'POST',
      body: JSON.stringify({ role }),
    })
    await load()
    await auth.fetchMe(true)
  } catch (e: any) {
    notify(e?.message || '修改角色失败')
    await load()
  }
}

async function removeMember(member: any) {
  if (!confirm(`移除成员「${member.email}」？对方将失去本租户的数据访问权限。`)) return
  try {
    const result = await apiFetch<any>(`/api/tenant/members/${encodeURIComponent(member.userId)}`, {
      method: 'DELETE',
    })
    await load()
    await auth.fetchMe(true)
    if (result?.self) {
      window.location.reload()
      return
    }
    notify('已移除成员')
  } catch (e: any) {
    notify(e?.message || '移除失败')
  }
}

function openRename() {
  dialogError.value = ''
  tenantName.value = info.value?.name || ''
  renameOpen.value = true
}

async function rename() {
  if (!tenantName.value.trim()) {
    dialogError.value = '请填写租户名称'
    return
  }
  saving.value = true
  dialogError.value = ''
  try {
    await apiFetch('/api/tenant/rename', {
      method: 'POST',
      body: JSON.stringify({ name: tenantName.value.trim() }),
    })
    renameOpen.value = false
    await load()
    await auth.fetchMe(true)
    notify('已更新租户名称')
  } catch (e: any) {
    dialogError.value = e?.message || '保存失败'
  } finally {
    saving.value = false
  }
}

onMounted(async () => {
  await auth.fetchMe()
  await load()
})
</script>

<style scoped>
.tenant-card {
  margin-bottom: 16px;
}

.tenant-head {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 12px;
  flex-wrap: wrap;
}

.tenant-title {
  font-size: 1.2rem;
  font-weight: 600;
  color: var(--rs-text-primary);
}

.tenant-sub {
  margin-top: 4px;
  font-size: 0.8rem;
  color: var(--rs-text-secondary);
}

.member-title {
  display: flex;
  align-items: center;
  gap: 8px;
  font-size: 1rem;
}

.member-email {
  display: flex;
  align-items: center;
  gap: 4px;
}
</style>
