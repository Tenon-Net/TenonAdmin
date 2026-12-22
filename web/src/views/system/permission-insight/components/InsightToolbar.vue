<script setup lang="ts">
/** 权限透视顶部工具栏：视角切换、全局快查联想、回退历史与健康检查入口。 */
import { NAutoComplete, NBadge, NButton } from 'naive-ui'
import { useI18n } from 'vue-i18n'
import AppIcon from '@/components/AppIcon.vue'
import type { InsightFocusKind } from '../insightModel'

const quickQuery = defineModel<string>('quickQuery', { required: true })

defineProps<{
  mode: InsightFocusKind
  canUserMode: boolean
  canRoleMode: boolean
  canMenuMode: boolean
  canOverview: boolean
  overviewLoading: boolean
  healthIssueCount: number
  canGoBack: boolean
  quickOptions: Array<{ label: string; value: string }>
}>()

const emit = defineEmits<{
  switchMode: [mode: InsightFocusKind]
  quickSelect: [value: string]
  goBack: []
  openHealth: []
}>()

const { t } = useI18n()
</script>

<template>
  <header class="top-toolbar">
    <div class="mode-switch" role="group">
      <n-button
        v-if="canUserMode"
        size="small"
        :type="mode === 'user' ? 'primary' : 'default'"
        :secondary="mode !== 'user'"
        @click="emit('switchMode', 'user')"
      >
        {{ t('permissionInsight.modes.user') }}
      </n-button>
      <n-button
        v-if="canRoleMode"
        size="small"
        :type="mode === 'role' ? 'primary' : 'default'"
        :secondary="mode !== 'role'"
        @click="emit('switchMode', 'role')"
      >
        {{ t('permissionInsight.modes.role') }}
      </n-button>
      <n-button
        v-if="canMenuMode"
        size="small"
        :type="mode === 'menu' ? 'primary' : 'default'"
        :secondary="mode !== 'menu'"
        @click="emit('switchMode', 'menu')"
      >
        {{ t('permissionInsight.modes.menu') }}
      </n-button>
    </div>

    <div class="toolbar-search">
      <n-auto-complete
        v-model:value="quickQuery"
        size="small"
        :options="quickOptions"
        :placeholder="t('permissionInsight.searchPlaceholder')"
        clearable
        @select="(val: string) => emit('quickSelect', val)"
      >
        <template #prefix><AppIcon icon="ph:magnifying-glass" :size="14" /></template>
      </n-auto-complete>
    </div>

    <div class="toolbar-actions">
      <n-button v-if="canGoBack" size="small" secondary @click="emit('goBack')">
        <template #icon><AppIcon icon="ph:arrows-left-right-duotone" :size="14" /></template>
        {{ t('permissionInsight.back') }}
      </n-button>
      <n-badge v-if="canOverview" :value="healthIssueCount" :max="99" :show="healthIssueCount > 0">
        <n-button size="small" secondary :loading="overviewLoading" @click="emit('openHealth')">
          <template #icon><AppIcon icon="ph:warning-octagon-duotone" :size="14" /></template>
          {{ t('permissionInsight.healthCheck') }}
        </n-button>
      </n-badge>
    </div>
  </header>
</template>

<style scoped>
.top-toolbar {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 12px;
  padding: 10px 14px;
  background: var(--color-bg-container);
  border: 1px solid var(--color-border);
  border-radius: var(--radius-lg);
}

.mode-switch {
  display: inline-flex;
  gap: 6px;
}

.toolbar-search {
  flex: 1;
  min-width: 220px;
  max-width: 420px;
}

.toolbar-actions {
  margin-left: auto;
  display: inline-flex;
  align-items: center;
  gap: 8px;
}
</style>
