import { computed, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { apiFetch } from './api'
import { t } from '../i18n'

export const ALL_FOLDERS = '全部分组'
export const NO_FOLDER_LABEL = '（未分类）'

/// Display label for the folder filter (keeps the stored sentinel value unchanged).
export function folderFilterTitle(value: string) {
  if (value === ALL_FOLDERS) return t('全部分组')
  if (value === NO_FOLDER_LABEL) return t('（未分类）')
  return value
}

export type FolderInfo = { kind: string; project: string; name: string; count: number }

/// Folder buckets reported by the backend; refreshed after every move/rename.
export const folderIndex = ref<FolderInfo[]>([])

export async function loadFolders() {
  try {
    folderIndex.value = await apiFetch<FolderInfo[]>('/api/folders')
  } catch {
    folderIndex.value = []
  }
}

/// Folder names of one kind (optionally one project), sorted.
export function foldersFor(kind: string, project?: string) {
  const names = new Set<string>()
  for (const item of folderIndex.value) {
    if (item.kind !== kind) continue
    if (project && project !== '全部项目' && item.project !== project) continue
    if (item.name) names.add(item.name)
  }
  return Array.from(names).sort((a, b) => a.localeCompare(b, 'zh-CN'))
}

/// True when the definition belongs to the selected folder (未分类 is a real bucket).
export function inFolder(item: any, folder: string) {
  if (!folder || folder === ALL_FOLDERS) return true
  const value = String(item?.folder || '').trim()
  return folder === NO_FOLDER_LABEL ? value.length === 0 : value === folder
}

/// Moves one definition; returns true on success.
export async function moveToFolder(kind: string, id: string, folder: string | null) {
  try {
    await apiFetch('/api/folders/move', {
      method: 'POST',
      body: JSON.stringify({ kind, id, folder: folder || '' }),
    })
    await loadFolders()
    return true
  } catch (e: any) {
    alert(e?.message || t('移动失败'))
    return false
  }
}

/// Renames (or merges) a folder; returns how many definitions moved.
export async function renameFolder(kind: string, project: string, from: string, to: string) {
  try {
    const result = await apiFetch<{ moved: number }>('/api/folders/rename', {
      method: 'POST',
      body: JSON.stringify({ kind, project, from, to }),
    })
    await loadFolders()
    return result?.moved || 0
  } catch (e: any) {
    alert(e?.message || t('重命名失败'))
    return 0
  }
}

/// Folder filter bound to ?folder= so the sidebar tree, URL and page stay in sync.
export function useFolderFilter() {
  const route = useRoute()
  const router = useRouter()
  const folderFilter = ref(ALL_FOLDERS)

  function syncFromRoute() {
    const value = String(route.query.folder || '').trim()
    folderFilter.value = value || ALL_FOLDERS
  }

  const folderOptions = computed(() => {
    const project = String(route.query.project || '').trim()
    return [ALL_FOLDERS, ...foldersFor(String(route.meta.folderKind || ''), project).map((name) => name)]
  })

  function onFolderChange(value: string) {
    const next = value || ALL_FOLDERS
    folderFilter.value = next
    const query: Record<string, string> = {}
    for (const [key, raw] of Object.entries(route.query)) {
      if (key === 'folder') continue
      if (typeof raw === 'string') query[key] = raw
    }
    if (next !== ALL_FOLDERS) query.folder = next
    void router.replace({ query })
  }

  syncFromRoute()
  watch(() => route.query.folder, syncFromRoute)

  return { folderFilter, folderOptions, onFolderChange }
}
