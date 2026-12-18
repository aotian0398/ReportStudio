<template>
  <div class="rs-page">
    <div class="rs-page-header">
      <div>
        <h1 class="rs-page-title">{{ $t('租户成员') }}</h1>
        <p class="rs-page-subtitle">{{ $t('管理当前租户的成员与角色；不同租户的数据完全隔离。') }}</p>
      </div>
      <div class="rs-page-actions">
        <v-btn variant="outlined" prepend-icon="mdi-refresh" :loading="loading" @click="load">{{ $t('刷新') }}</v-btn>
        <v-btn v-if="info?.canManage" color="primary" prepend-icon="mdi-account-plus" @click="openInvite"> {{ $t('邀请成员') }} </v-btn>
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
              <div class="tenant-sub"> {{ $t('租户 ID：') }}{{ info.id }}{{ $t('，创建于') }} {{ formatDateTime(info.createdAt) }}{{ $t('， 我的角色：') }}{{ roleLabel(info.role) }}
              </div>
            </div>
            <v-btn v-if="info.canManage" variant="outlined" prepend-icon="mdi-pencil-outline" @click="openRename"> {{ $t('重命名') }} </v-btn>
          </div>
        </v-card-text>
      </v-card>

      <v-card class="tenant-card" variant="outlined">
        <v-card-title class="member-title"> {{ $t('角色') }} <v-chip size="x-small" variant="tonal" color="primary">{{ roleList.length }} {{ $t('个') }}</v-chip>
          <v-spacer />
          <v-btn
            v-if="info.canManage"
            size="small"
            variant="outlined"
            color="primary"
            prepend-icon="mdi-plus"
            @click="openCreateRole"
          > {{ $t('新建角色') }} </v-btn>
        </v-card-title>
        <v-card-text>
          <div class="text-caption rs-muted mb-3"> {{ $t('自定义角色只用于') }}<b>{{ $t('行级安全（RLS）') }}</b>{{ $t('：到「数据源 → 编辑 → 行级安全」里为角色添加过滤条件。 自定义角色没有功能权限差异，只决定能看到哪些数据行——没有规则放行的数据源，一行也看不到。') }} </div>
          <v-table density="compact">
            <thead>
              <tr>
                <th>{{ $t('角色') }}</th>
                <th style="width: 100px">{{ $t('类型') }}</th>
                <th style="width: 90px">{{ $t('成员数') }}</th>
                <th v-if="info.canManage" style="width: 70px"></th>
              </tr>
            </thead>
            <tbody>
              <tr v-for="role in roleList" :key="role.name">
                <td>{{ roleLabel(role.name) }}</td>
                <td>
                  <v-chip size="small" variant="tonal" :color="role.builtIn ? 'blue' : 'teal'">
                    {{ role.builtIn ? $t('内置') : $t('自定义') }}
                  </v-chip>
                </td>
                <td>{{ memberCount(role.name) }}</td>
                <td v-if="info.canManage" class="text-right">
                  <v-btn
                    v-if="!role.builtIn"
                    size="small"
                    variant="text"
                    color="error"
                    icon="mdi-delete-outline"
                    :title="$t('删除角色')"
                    @click="removeRole(role)"
                  />
                </td>
              </tr>
              <tr v-if="!roleList.length">
                <td :colspan="info.canManage ? 4 : 3" class="text-center text-caption text-medium-emphasis py-4"> {{ $t('暂无角色') }} </td>
              </tr>
            </tbody>
          </v-table>
          <div class="text-caption rs-muted mt-2"> {{ $t('只有租户所有者（或平台管理员）可以创建、删除角色以及把角色分配给成员。') }} </div>
        </v-card-text>
      </v-card>

      <v-card variant="outlined">
        <v-card-title class="member-title"> {{ $t('成员') }} <v-chip size="x-small" variant="tonal" color="primary">{{ info.seats }} {{ $t('人') }}</v-chip>
        </v-card-title>
        <v-card-text>
          <v-table density="compact">
            <thead>
              <tr>
                <th>{{ $t('邮箱') }}</th>
                <th style="width: 180px">{{ $t('角色') }}</th>
                <th style="width: 160px">{{ $t('加入时间') }}</th>
                <th style="width: 90px"></th>
              </tr>
            </thead>
            <tbody>
              <tr v-for="member in info.members" :key="member.userId">
                <td>
                  <div class="member-email">
                    {{ member.email }}
                    <v-chip v-if="member.isSelf" size="x-small" variant="text" color="primary">{{ $t('你') }}</v-chip>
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
                    style="max-width: 170px"
                    @update:model-value="(value) => changeRole(member, value)"
                  />
                  <v-chip v-else size="small" variant="tonal">
                    {{ roleLabel(member.role) }}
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
                    :title="$t('移除成员')"
                    @click="removeMember(member)"
                  />
                </td>
              </tr>
              <tr v-if="!info.members.length">
                <td colspan="4" class="text-center text-caption text-medium-emphasis py-6">{{ $t('暂无成员') }}</td>
              </tr>
            </tbody>
          </v-table>

          <v-alert type="info" variant="tonal" density="compact" class="mt-4"> {{ $t('邀请使用“已注册邮箱”。对方需要先在本系统注册账号，加入后登录，在顶部租户菜单中即可切换到本租户。') }} </v-alert>
        </v-card-text>
      </v-card>
    </template>

    <v-dialog v-model="inviteOpen" max-width="520" persistent>
      <v-card>
        <v-card-title>{{ $t('邀请成员') }}</v-card-title>
        <v-card-text>
          <v-text-field
            v-model="inviteEmail"
            :label="$t('对方注册邮箱')"
            type="email"
            autofocus
            class="mb-3"
            @keyup.enter="invite"
          />
          <v-select v-model="inviteRole" :items="roleOptions" :label="$t('角色')" />
          <div class="text-caption rs-muted"> {{ $t('所有者可以管理成员与租户设置；其他角色可以查看和编辑该租户的数据，但可见的数据行由各自的行级安全规则决定。') }} </div>
          <v-alert v-if="dialogError" type="error" variant="tonal" density="compact" class="mt-3">
            {{ dialogError }}
          </v-alert>
        </v-card-text>
        <v-card-actions>
          <v-spacer />
          <v-btn variant="text" @click="inviteOpen = false">{{ $t('取消') }}</v-btn>
          <v-btn color="primary" :loading="saving" @click="invite">{{ $t('添加') }}</v-btn>
        </v-card-actions>
      </v-card>
    </v-dialog>

    <v-dialog v-model="roleOpen" max-width="480" persistent>
      <v-card>
        <v-card-title>{{ $t('新建角色') }}</v-card-title>
        <v-card-text>
          <v-text-field
            v-model="newRoleName"
            :label="$t('角色名称')"
            maxlength="30"
            counter
            autofocus
            class="mb-2"
            @keyup.enter="createRole"
          />
          <div class="text-caption rs-muted"> {{ $t('角色只用于数据源的行级安全（RLS）过滤，不改变功能权限。创建后请到「数据源 → 编辑 → 行级安全」里为该角色添加规则，再为成员分配这个角色。') }} </div>
          <v-alert v-if="dialogError" type="error" variant="tonal" density="compact" class="mt-3">
            {{ dialogError }}
          </v-alert>
        </v-card-text>
        <v-card-actions>
          <v-spacer />
          <v-btn variant="text" @click="roleOpen = false">{{ $t('取消') }}</v-btn>
          <v-btn color="primary" :loading="saving" @click="createRole">{{ $t('创建') }}</v-btn>
        </v-card-actions>
      </v-card>
    </v-dialog>

    <v-dialog v-model="renameOpen" max-width="480" persistent>
      <v-card>
        <v-card-title>{{ $t('重命名租户') }}</v-card-title>
        <v-card-text>
          <v-text-field v-model="tenantName" :label="$t('租户名称')" autofocus @keyup.enter="rename" />
          <v-alert v-if="dialogError" type="error" variant="tonal" density="compact" class="mt-3">
            {{ dialogError }}
          </v-alert>
        </v-card-text>
        <v-card-actions>
          <v-spacer />
          <v-btn variant="text" @click="renameOpen = false">{{ $t('取消') }}</v-btn>
          <v-btn color="primary" :loading="saving" @click="rename">{{ $t('保存') }}</v-btn>
        </v-card-actions>
      </v-card>
    </v-dialog>

    <v-snackbar v-model="snack" :timeout="3000">{{ snackText }}</v-snackbar>
  </div>
</template>

<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import { apiFetch } from '../lib/api'
import { t } from '../i18n'
import { formatDateTime } from '../lib/format'
import { useAuthStore } from '../stores/auth'

type TenantRoleInfo = {
  name: string
  builtIn: boolean
  createdAt?: string | null
}

const auth = useAuthStore()
const loading = ref(true)
const saving = ref(false)
const error = ref('')
const info = ref<any>(null)
const roleList = ref<TenantRoleInfo[]>([])
const inviteOpen = ref(false)
const renameOpen = ref(false)
const roleOpen = ref(false)
const dialogError = ref('')
const inviteEmail = ref('')
const inviteRole = ref('Member')
const tenantName = ref('')
const newRoleName = ref('')
const snack = ref(false)
const snackText = ref('')

const roleOptions = computed(() => roleList.value.map((role) => ({ title: roleLabel(role.name), value: role.name })))

function roleLabel(role: string | null | undefined) {
  if (!role) return t('成员')
  const lower = role.toLowerCase()
  if (lower === 'owner') return t('所有者')
  if (lower === 'member') return t('成员')
  return role
}

function memberCount(role: string) {
  const lower = (role || '').toLowerCase()
  return (info.value?.members || []).filter((member: any) => (member.role || '').toLowerCase() === lower).length
}

async function load() {
  loading.value = true
  error.value = ''
  try {
    const [tenant, roles] = await Promise.all([
      apiFetch<any>('/api/tenant'),
      apiFetch<TenantRoleInfo[]>('/api/tenant/roles'),
    ])
    info.value = tenant
    roleList.value = roles || []
  } catch (e: any) {
    error.value = e?.message || t('加载失败')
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

function openCreateRole() {
  dialogError.value = ''
  newRoleName.value = ''
  roleOpen.value = true
}

async function createRole() {
  const name = newRoleName.value.trim()
  if (!name) {
    dialogError.value = t('请填写角色名称')
    return
  }
  saving.value = true
  dialogError.value = ''
  try {
    await apiFetch('/api/tenant/roles', {
      method: 'POST',
      body: JSON.stringify({ name }),
    })
    roleOpen.value = false
    notify(t('角色「{name}」已创建', { name }))
    await load()
  } catch (e: any) {
    dialogError.value = e?.message || t('创建角色失败')
  } finally {
    saving.value = false
  }
}

async function removeRole(role: TenantRoleInfo) {
  if (!confirm(t('删除角色「{name}」？', { name: role.name }))) return
  try {
    await apiFetch(`/api/tenant/roles/${encodeURIComponent(role.name)}`, { method: 'DELETE' })
    notify(t('已删除角色'))
    await load()
  } catch (e: any) {
    notify(e?.message || t('删除角色失败'))
  }
}

async function invite() {
  if (!inviteEmail.value.trim()) {
    dialogError.value = t('请填写对方注册邮箱')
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
    notify(t('已添加成员，对方登录后可在顶部切换租户'))
    await load()
    await auth.fetchMe(true)
  } catch (e: any) {
    dialogError.value = e?.message || t('添加失败')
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
    notify(e?.message || t('修改角色失败'))
    await load()
  }
}

async function removeMember(member: any) {
  if (!confirm(t('移除成员「{email}」？对方将失去本租户的数据访问权限。', { email: member.email }))) return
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
    notify(t('已移除成员'))
  } catch (e: any) {
    notify(e?.message || t('移除失败'))
  }
}

function openRename() {
  dialogError.value = ''
  tenantName.value = info.value?.name || ''
  renameOpen.value = true
}

async function rename() {
  if (!tenantName.value.trim()) {
    dialogError.value = t('请填写租户名称')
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
    notify(t('已更新租户名称'))
  } catch (e: any) {
    dialogError.value = e?.message || t('保存失败')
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
