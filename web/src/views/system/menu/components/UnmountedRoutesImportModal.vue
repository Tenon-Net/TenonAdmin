<script setup lang="ts">
import { computed, ref, shallowRef, watch } from 'vue'
import {
  NAlert, NButton, NCheckbox, NEmpty, NInput, NInputNumber, NSelect, NSpace, NTag, useMessage,
} from 'naive-ui'
import { useI18n } from 'vue-i18n'
import AppIcon from '@/components/AppIcon.vue'
import FormContainer from '@/components/FormContainer/index.vue'
import { useAuthStore } from '@/stores/auth'
import { menuApi } from '@/api'
import { translateError } from '@/utils/error'
import { MenuType, type MenuInput, type MenuTreeNode } from '@/types/menu'
import type { ApiId, PermissionRouteItem } from '@/types/api'
import {
  extractRoutePrefix, findUnmountedRoutes, groupRoutesByPrefix,
  suggestButtonTitleKey, suggestParentIdForPrefix,
} from '../menuSeedTools'

interface ImportRow {
  code: string
  method: string
  path: string
  prefix: string
  title: string
  sort: number
  checked: boolean
}

const show = defineModel<boolean>('show', { default: false })
const props = defineProps<{
  tree: MenuTreeNode[]
  routes: PermissionRouteItem[]
}>()
const emit = defineEmits<{ imported: [] }>()

const { t } = useI18n()
const message = useMessage()
const auth = useAuthStore()

const ALL_PREFIXES = '__ALL__'
const selectedPrefix = shallowRef<string>(ALL_PREFIXES)
const targetParentId = shallowRef<ApiId | null>(null)
const keyword = shallowRef('')
const rows = ref<ImportRow[]>([])

const unmountedRoutes = computed(() => findUnmountedRoutes(props.routes, props.tree))
const prefixGroups = computed(() => groupRoutesByPrefix(unmountedRoutes.value))

const prefixOptions = computed(() => [
  { label: `${t('menu.allPrefixes')} (${unmountedRoutes.value.length})`, value: ALL_PREFIXES },
  ...prefixGroups.value.map((g) => ({ label: `${g.prefix} (${g.routes.length})`, value: g.prefix })),
])

const parentOptions = computed(() => {
  const opts: { label: string; value: ApiId }[] = []
  const walk = (nodes: MenuTreeNode[], ancestors: string[]) => {
    for (const n of nodes) {
      if (n.type === MenuType.Button) continue
      // 角色授权表（GrantMenuTable）仅收集挂载在页面节点（Menu）下的按钮权限，禁止目录作为导入目标
      if (n.type === MenuType.Menu) {
        const label = ancestors.length ? `${ancestors.join(' / ')} / ${n.title}` : n.title
        opts.push({ label, value: n.id })
      }
      if (n.children.length) walk(n.children, [...ancestors, n.title])
    }
  }
  walk(props.tree, [])
  return opts
})

const maxSortByParent = computed(() => {
  const map = new Map<string, number>()
  const walk = (nodes: MenuTreeNode[]) => {
    for (const n of nodes) {
      const maxChildSort = n.children
        .filter((c) => c.type === MenuType.Button)
        .reduce((acc, c) => Math.max(acc, c.sort), 0)
      map.set(String(n.id), maxChildSort)
      if (n.children.length) walk(n.children)
    }
  }
  walk(props.tree)
  return map
})

function findSuggestedTitle(route: PermissionRouteItem): string {
  const key = suggestButtonTitleKey(route)
  return key ? t(key) : route.method
}

function initFromRoutes() {
  keyword.value = ''
  selectedPrefix.value = prefixGroups.value[0]?.prefix ?? ALL_PREFIXES
  const suggestedParent = selectedPrefix.value !== ALL_PREFIXES
    ? suggestParentIdForPrefix(props.tree, selectedPrefix.value)
    : null
  targetParentId.value = suggestedParent
  const baseSort = suggestedParent != null ? (maxSortByParent.value.get(String(suggestedParent)) ?? 0) : 0

  rows.value = unmountedRoutes.value.map((r, i) => {
    const prefix = extractRoutePrefix(r.path)
    return {
      code: r.code,
      method: r.method,
      path: r.path,
      prefix,
      title: findSuggestedTitle(r),
      sort: baseSort + i + 1,
      checked: selectedPrefix.value !== ALL_PREFIXES && prefix === selectedPrefix.value,
    }
  })
}

watch(show, (opened) => {
  if (opened) initFromRoutes()
})

watch(selectedPrefix, (prefix) => {
  if (!show.value || prefix === ALL_PREFIXES) return
  const suggested = suggestParentIdForPrefix(props.tree, prefix)
  targetParentId.value = suggested
  const base = suggested != null ? (maxSortByParent.value.get(String(suggested)) ?? 0) : 0
  let offset = 1
  for (const r of rows.value) {
    const matched = r.prefix === prefix
    // 切换前缀时清空跨前缀隐藏项的勾选，避免保存时把前一组路由错挂到新目标页面下
    r.checked = matched
    if (matched) r.sort = base + offset++
  }
})

watch(targetParentId, (pid) => {
  if (!show.value || pid == null) return
  const base = maxSortByParent.value.get(String(pid)) ?? 0
  let offset = 1
  for (const r of rows.value) {
    if (selectedPrefix.value === ALL_PREFIXES || r.prefix === selectedPrefix.value) {
      r.sort = base + offset++
    }
  }
})

const visibleRows = computed(() => {
  const kw = keyword.value.trim().toLowerCase()
  return rows.value.filter((r) => {
    if (selectedPrefix.value !== ALL_PREFIXES && r.prefix !== selectedPrefix.value) return false
    if (!kw) return true
    return r.method.toLowerCase().includes(kw) || r.path.toLowerCase().includes(kw) || r.title.toLowerCase().includes(kw)
  })
})

const checkedRows = computed(() => rows.value.filter((r) => r.checked))

function selectVisible() {
  for (const r of visibleRows.value) r.checked = true
}

function clearSelection() {
  for (const r of rows.value) r.checked = false
}

function methodTagType(method: string): 'info' | 'success' | 'warning' | 'error' | 'default' {
  const m = method.toUpperCase()
  if (m === 'GET') return 'info'
  if (m === 'POST') return 'success'
  if (m === 'PUT' || m === 'PATCH') return 'warning'
  if (m === 'DELETE') return 'error'
  return 'default'
}

async function handleSubmit() {
  if (targetParentId.value == null) {
    message.warning(t('menu.targetParentRequired'))
    return false
  }
  const picked = checkedRows.value
  if (!picked.length) return false

  const payload: MenuInput[] = picked.map((r) => ({
    parentId: targetParentId.value!,
    type: MenuType.Button,
    title: r.title.trim() || r.method,
    permission: r.code,
    sort: typeof r.sort === 'number' && Number.isFinite(r.sort) ? Math.max(0, Math.trunc(r.sort)) : 0,
    enabled: true,
    moduleId: null,
    path: '',
    component: '',
    icon: '',
    visible: true,
  }))

  if (auth.hasPerm('POST:/api/v1/sys/menu/batch-add')) {
    try {
      await menuApi.batchAdd(payload)
      message.success(t('menu.importSuccess', { n: payload.length }))
      emit('imported')
      show.value = false
    } catch (e) {
      message.error(translateError(e))
      return false
    }
    return
  }

  const savedCodes: string[] = []
  try {
    for (const item of payload) {
      await menuApi.add(item)
      savedCodes.push(item.permission)
    }
    message.success(t('menu.importSuccess', { n: payload.length }))
    emit('imported')
    show.value = false
  } catch (e) {
    // 逐条回退途中失败：把已成功的从待导入列表剔除并刷新父树，防止重试时重复创建
    if (savedCodes.length) {
      rows.value = rows.value.filter((r) => !savedCodes.includes(r.code))
      emit('imported')
    }
    message.error(translateError(e))
    return false
  }
}
</script>

<template>
  <FormContainer
    v-model:show="show"
    :title="t('menu.importUnmountedTitle')"
    :width="820"
    :on-confirm="handleSubmit"
    :confirm-text="t('common.save')"
  >
    <n-space vertical :size="12">
      <n-alert type="info" :show-icon="true">{{ t('menu.importUnmountedHint') }}</n-alert>
      <n-empty v-if="!rows.length" :description="t('menu.noUnmountedRoutes')" class="empty-box" />
      <template v-else>
        <div class="filter-bar">
          <n-select
            v-model:value="selectedPrefix"
            :options="prefixOptions"
            filterable
            :placeholder="t('menu.routePrefix')"
            class="prefix-select"
          />
          <n-select
            v-model:value="targetParentId"
            :options="parentOptions"
            filterable
            clearable
            :placeholder="t('menu.targetParent')"
            class="parent-select"
          />
          <n-input
            v-model:value="keyword"
            clearable
            :placeholder="t('menu.batchSearchPlaceholder')"
            class="keyword-input"
          >
            <template #prefix><AppIcon icon="ph:magnifying-glass" :size="16" /></template>
          </n-input>
        </div>

        <n-space justify="space-between" align="center">
          <n-space :size="8">
            <n-button size="small" @click="selectVisible">{{ t('menu.selectVisible') }}</n-button>
            <n-button size="small" quaternary @click="clearSelection">{{ t('menu.clearSelection') }}</n-button>
          </n-space>
          <span class="selected-hint">{{ t('menu.selectedCount', { n: checkedRows.length }) }}</span>
        </n-space>

        <n-empty v-if="!visibleRows.length" :description="t('menu.noUnmountedRoutes')" class="empty-box" />
        <div v-else class="route-list">
          <div v-for="r in visibleRows" :key="r.code" class="route-row">
            <n-checkbox v-model:checked="r.checked" />
            <n-tag size="small" :bordered="false" :type="methodTagType(r.method)" class="method-tag">
              {{ r.method }}
            </n-tag>
            <span class="route-path" :title="r.code">{{ r.path }}</span>
            <n-input
              v-model:value="r.title"
              size="small"
              :disabled="!r.checked"
              :placeholder="t('menu.buttonTitle')"
              class="title-input"
            />
            <n-input-number
              :value="r.sort"
              :precision="0"
              size="small"
              :min="0"
              :disabled="!r.checked"
              class="sort-input"
              @update:value="(v) => { r.sort = typeof v === 'number' && Number.isFinite(v) ? Math.max(0, Math.trunc(v)) : 0 }"
            />
          </div>
        </div>
      </template>
    </n-space>
  </FormContainer>
</template>

<style scoped>
.empty-box {
  padding: 24px 0;
}
.filter-bar {
  display: grid;
  grid-template-columns: 1fr 1fr 1fr;
  gap: 8px;
}
.prefix-select,
.parent-select,
.keyword-input {
  width: 100%;
}
.selected-hint {
  font-size: var(--font-size-xs);
  color: var(--color-text-secondary, #666);
}
.route-list {
  max-height: 50vh;
  overflow: auto;
  display: flex;
  flex-direction: column;
  gap: 8px;
}
.route-row {
  display: flex;
  align-items: center;
  gap: 8px;
}
.method-tag {
  width: 68px;
  justify-content: center;
  flex-shrink: 0;
}
.route-path {
  flex: 1;
  min-width: 0;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
  font-family: ui-monospace, SFMono-Regular, Menlo, Monaco, Consolas, monospace;
  font-size: var(--font-size-xs);
}
.title-input {
  width: 150px;
  flex-shrink: 0;
}
.sort-input {
  width: 96px;
  flex-shrink: 0;
}
</style>
