<script setup lang="ts">
import { computed, nextTick, watch, shallowRef, useTemplateRef } from 'vue'
import { useRouter } from 'vue-router'
import { NModal, NInput, NScrollbar, NEmpty } from 'naive-ui'
import AppIcon from '@/components/AppIcon.vue'
import { onKeyStroke } from '@vueuse/core'
import { useI18n } from 'vue-i18n'
import { useMenuFlat, type MenuLeaf } from '@/composables/useMenuFlat'
import { isHttpUrl } from '@/utils/url'

type Hit = {
  path: string
  display: string
  subLabel: string
  icon?: string
  query?: Record<string, string>
}

const show = defineModel<boolean>('show', { default: false })
const router = useRouter()
const { t } = useI18n()
const leaves = useMenuFlat()

const q = shallowRef('')
const cursor = shallowRef(0)
const inputRef = useTemplateRef<InstanceType<typeof NInput>>('inputRef')

const hasInsightPage = computed(() => leaves.value.some((l) => l.path === '/system/permission-insight'))

// 标题含 '.' 视为 i18n key(如 menu.dashboard)、否则为字面量——与 useMenuFlat 同一约定。
function label(item: MenuLeaf) {
  return item.title.includes('.') ? t(item.title) : item.title
}

const results = computed<Hit[]>(() => {
  const raw = q.value.trim()
  if (hasInsightPage.value && raw.startsWith('?')) {
    const queryTerm = raw.slice(1).trim()
    const presets: Hit[] = [
      { path: '/system/permission-insight', display: t('settings.searchPresetUnused'), subLabel: '/system/permission-insight', icon: 'ph:list-magnifying-glass-duotone', query: { finding: 'unusedRoles' } },
      { path: '/system/permission-insight', display: t('settings.searchPresetOrphan'), subLabel: '/system/permission-insight', icon: 'ph:list-magnifying-glass-duotone', query: { finding: 'orphanMenus' } },
      { path: '/system/permission-insight', display: t('settings.searchPresetOverlap'), subLabel: '/system/permission-insight', icon: 'ph:list-magnifying-glass-duotone', query: { finding: 'overlapUsers' } },
      { path: '/system/permission-insight', display: t('settings.searchPresetNoRole'), subLabel: '/system/permission-insight', icon: 'ph:list-magnifying-glass-duotone', query: { finding: 'noRoleUsers' } },
      { path: '/system/permission-insight', display: t('settings.searchPresetHighSens'), subLabel: '/system/permission-insight', icon: 'ph:list-magnifying-glass-duotone', query: { finding: 'highSensitivity' } },
    ]
    if (!queryTerm) return presets
    return [
      {
        path: '/system/permission-insight',
        display: t('settings.searchInsightTitle', { query: queryTerm }),
        subLabel: t('settings.searchInsightHint'),
        icon: 'ph:list-magnifying-glass-duotone',
        query: { q: queryTerm },
      },
      ...presets.filter((p) => p.display.toLowerCase().includes(queryTerm.toLowerCase())),
    ]
  }

  const list: Hit[] = leaves.value.map((l) => ({
    path: l.path,
    display: label(l),
    subLabel: l.breadcrumb.join(' / '),
    icon: l.icon,
  }))
  const kw = raw.toLowerCase()
  if (!kw) return list
  return list.filter((l) => l.display.toLowerCase().includes(kw) || l.path.toLowerCase().includes(kw))
})

watch(results, () => (cursor.value = 0))
watch(show, (v) => {
  if (v) {
    q.value = ''
    cursor.value = 0
    nextTick(() => inputRef.value?.focus())
  }
})

function go(item?: Hit) {
  if (item) {
    if (item.query) void router.push({ path: item.path, query: item.query })
    else if (isHttpUrl(item.path)) window.open(item.path, '_blank', 'noopener,noreferrer')
    else void router.push(item.path)
  }
  show.value = false
}

// esc/highlight 产物走模板 v-html:必须先转义原文、再插 <mark>,顺序颠倒即 XSS。
function esc(s: string) {
  return s.replace(/[&<>"]/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' })[c] ?? c)
}
function highlight(text: string) {
  const raw = q.value.trim()
  const kw = raw.startsWith('?') ? raw.slice(1).trim() : raw
  const safe = esc(text)
  if (!kw) return safe
  const k = esc(kw)
  const i = safe.toLowerCase().indexOf(k.toLowerCase())
  if (i === -1) return safe
  return safe.slice(0, i) + '<mark>' + safe.slice(i, i + k.length) + '</mark>' + safe.slice(i + k.length)
}

// 全局热键 Ctrl/Cmd+K 开关面板
onKeyStroke('k', (e) => {
  if (e.ctrlKey || e.metaKey) {
    e.preventDefault()
    show.value = !show.value
  }
})
onKeyStroke('ArrowDown', (e) => {
  if (!show.value) return
  e.preventDefault()
  cursor.value = Math.min(cursor.value + 1, results.value.length - 1)
})
onKeyStroke('ArrowUp', (e) => {
  if (!show.value) return
  e.preventDefault()
  cursor.value = Math.max(cursor.value - 1, 0)
})
onKeyStroke('Enter', (e) => {
  if (!show.value) return
  e.preventDefault()
  go(results.value[cursor.value])
})
</script>

<template>
  <n-modal v-model:show="show" transform-origin="center">
    <div class="palette">
      <div class="search">
        <AppIcon icon="lucide:search" :size="18" class="sicon" />
        <n-input
          ref="inputRef"
          v-model:value="q"
          :placeholder="t('settings.searchPlaceholder')"
          :bordered="false"
          size="large"
        />
      </div>
      <n-scrollbar style="max-height: 52vh">
        <div v-if="results.length" class="list">
          <div
            v-for="(item, i) in results"
            :key="`${item.path}:${item.display}:${i}`"
            class="item"
            :class="{ active: i === cursor }"
            @click="go(item)"
            @mouseenter="cursor = i"
          >
            <AppIcon v-if="item.icon" :icon="item.icon" :size="18" class="iicon" />
            <span class="ititle" v-html="highlight(item.display)" />
            <span class="ipath">{{ item.subLabel }}</span>
          </div>
        </div>
        <n-empty v-else :description="t('settings.searchEmpty')" class="empty" />
      </n-scrollbar>
      <div class="hint">{{ t('settings.searchHint') }}</div>
    </div>
  </n-modal>
</template>

<style scoped>
.palette {
  width: 560px;
  max-width: 92vw;
  background: var(--color-bg-container);
  border: 1px solid var(--color-border);
  border-radius: var(--radius-lg);
  box-shadow: var(--shadow-3);
  overflow: hidden;
}
.search {
  display: flex;
  align-items: center;
  gap: 8px;
  padding: 6px 16px;
  border-bottom: 1px solid var(--color-border);
}
.sicon {
  color: var(--color-text-tertiary);
  flex-shrink: 0;
}
.list {
  padding: 8px;
}
.item {
  display: flex;
  align-items: center;
  gap: 10px;
  height: 44px;
  padding: 0 12px;
  border-radius: var(--radius-md);
  cursor: pointer;
  color: var(--color-text-primary);
}
.item.active {
  background: var(--color-primary-light);
  color: var(--color-primary);
}
.iicon {
  flex-shrink: 0;
}
.ititle {
  font-size: var(--font-size-md);
}
.ititle :deep(mark) {
  background: transparent;
  color: var(--color-primary);
  font-weight: 600;
}
.ipath {
  margin-left: auto;
  font-size: var(--font-size-sm);
  color: var(--color-text-tertiary);
}
.empty {
  padding: 32px 0;
}
.hint {
  padding: 8px 16px;
  border-top: 1px solid var(--color-border);
  font-size: var(--font-size-sm);
  color: var(--color-text-tertiary);
}
</style>
