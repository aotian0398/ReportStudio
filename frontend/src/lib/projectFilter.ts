import { computed, onMounted, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { t } from '../i18n'

export const ALL_PROJECTS = '全部项目'

/// Display label for the project filter (keeps the stored sentinel value unchanged).
export function projectFilterTitle(value: string) {
  return value === ALL_PROJECTS ? t('全部项目') : value
}

/// Shared project filter for the list pages: the dropdown is bound to ?project=<name> so the
/// sidebar tree, the browser URL and the page state stay in sync (refresh / share / back all work).
export function useProjectFilter() {
  const route = useRoute()
  const router = useRouter()
  const projectFilter = ref(ALL_PROJECTS)
  const projectNames = ref<string[]>([])

  const projectOptions = computed(() => [ALL_PROJECTS, ...projectNames.value])

  /// Real projects only — for the 所属项目 select in create / edit dialogs.
  const projectChoices = computed(() => {
    const names = projectNames.value.filter((name) => name && name !== ALL_PROJECTS)
    return names.length ? names : ['默认项目']
  })

  function syncFromRoute() {
    const value = String(route.query.project || '').trim()
    projectFilter.value = value && value !== ALL_PROJECTS ? value : ALL_PROJECTS
  }

  /// Registers the known project names; keeps the current selection if it still exists.
  function setProjectNames(names: (string | null | undefined)[]) {
    const unique = new Set<string>()
    for (const name of names) {
      const text = String(name || '').trim()
      if (text) unique.add(text)
    }
    projectNames.value = Array.from(unique).sort((a, b) => a.localeCompare(b, 'zh-CN'))
    if (projectFilter.value !== ALL_PROJECTS && !projectNames.value.includes(projectFilter.value)) {
      projectFilter.value = ALL_PROJECTS
    }
  }

  function onProjectChange(value: string) {
    const next = value || ALL_PROJECTS
    projectFilter.value = next
    const query: Record<string, string> = {}
    for (const [key, raw] of Object.entries(route.query)) {
      if (key === 'project') continue
      if (typeof raw === 'string') query[key] = raw
    }
    if (next !== ALL_PROJECTS) query.project = next
    void router.replace({ query })
  }

  onMounted(syncFromRoute)
  watch(() => route.query.project, syncFromRoute)

  return { projectFilter, projectOptions, projectChoices, setProjectNames, onProjectChange }
}
