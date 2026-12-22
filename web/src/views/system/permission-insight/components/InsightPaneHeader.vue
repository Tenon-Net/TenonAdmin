<script setup lang="ts">
/** 权限透视右栏头部：当前焦点对象身份摘要标签与视图切换（关系树/权限明细/数据范围）。 */
import { NTab, NTabs, NTag } from 'naive-ui'
import { useI18n } from 'vue-i18n'
import {
  DataScopeType,
  type MenuPermissionTrace,
  type RolePermissionTrace,
  type UserPermissionTrace,
} from '@/types/api'
import { countEffectiveRoleMenus, type InsightFocus } from '../insightModel'

const rightView = defineModel<'graph' | 'detail' | 'dataScope'>('rightView', { required: true })

defineProps<{
  focus: InsightFocus
  canOverview: boolean
  enabledActionMenuIds: Set<string>
  userTrace: UserPermissionTrace | null
  roleTrace: RolePermissionTrace | null
  menuTrace: MenuPermissionTrace | null
}>()

const { t } = useI18n()

function scopeLabel(scopeType?: DataScopeType | null): string {
  if (scopeType === DataScopeType.All) return t('role.scope.all')
  if (scopeType === DataScopeType.Org) return t('role.scope.org')
  if (scopeType === DataScopeType.OrgAndChildren) return t('role.scope.orgAndChildren')
  if (scopeType === DataScopeType.Self) return t('role.scope.self')
  if (scopeType === DataScopeType.Custom) return t('role.scope.custom')
  return t('role.scope.unconfigured')
}
</script>

<template>
  <div class="pane-head">
    <div class="pane-identity">
      <template v-if="focus.kind === 'user' && userTrace">
        <span class="pane-title">{{ userTrace.user.name }}</span>
        <span class="pane-sub">{{ userTrace.user.account }}</span>
        <span v-if="userTrace.user.orgName" class="pane-sub">· {{ userTrace.user.orgName }}</span>
        <n-tag v-if="userTrace.user.isSuperAdmin" size="tiny" type="warning" :bordered="false">
          {{ t('user.superAdmin') }}
        </n-tag>
        <n-tag v-if="!userTrace.user.enabled" size="tiny" type="error" :bordered="false">
          {{ t('permissionInsight.graph.disabled') }}
        </n-tag>
        <n-tag size="tiny" :bordered="false">
          {{ t('permissionInsight.sidebar.permsCount', { count: userTrace.effectiveMenuIds.length }) }}
        </n-tag>
      </template>

      <template v-else-if="focus.kind === 'role' && roleTrace">
        <span class="pane-title">{{ roleTrace.role.name }}</span>
        <span class="pane-sub">{{ roleTrace.role.code }}</span>
        <n-tag size="tiny" type="info" :bordered="false">{{ scopeLabel(roleTrace.role.scopeType) }}</n-tag>
        <n-tag v-if="!roleTrace.role.enabled" size="tiny" type="error" :bordered="false">
          {{ t('permissionInsight.graph.disabled') }}
        </n-tag>
        <n-tag size="tiny" :bordered="false">
          {{ t('permissionInsight.sidebar.holdersCount', { count: roleTrace.totalHolderCount }) }}
        </n-tag>
        <n-tag size="tiny" :bordered="false">
          {{
            t('permissionInsight.sidebar.permsCount', {
              count: countEffectiveRoleMenus(roleTrace.role.menuIds, enabledActionMenuIds),
            })
          }}
        </n-tag>
      </template>

      <template v-else-if="focus.kind === 'menu' && menuTrace">
        <span class="pane-title">{{ menuTrace.menu.title }}</span>
        <span v-if="menuTrace.breadcrumb.length > 0" class="pane-sub">
          {{ menuTrace.breadcrumb.join(' / ') }}
        </span>
        <n-tag v-if="!menuTrace.menu.enabled" size="tiny" type="error" :bordered="false">
          {{ t('permissionInsight.graph.disabled') }}
        </n-tag>
        <n-tag v-if="menuTrace.menu.isHighSensitivity" size="tiny" type="error" :bordered="false">
          {{ t('permissionInsight.graph.highSens') }}
        </n-tag>
      </template>
    </div>

    <n-tabs
      v-if="canOverview && (focus.kind === 'user' || focus.kind === 'role')"
      v-model:value="rightView"
      type="segment"
      size="small"
      class="view-tabs"
    >
      <n-tab name="graph">{{ t('permissionInsight.tabs.graph') }}</n-tab>
      <n-tab name="detail">{{ t('permissionInsight.tabs.detail') }}</n-tab>
      <n-tab name="dataScope">{{ t('permissionInsight.tabs.dataScope') }}</n-tab>
    </n-tabs>
  </div>
</template>

<style scoped>
.pane-head {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  justify-content: space-between;
  gap: 12px;
  padding: 12px 16px;
  border-bottom: 1px solid var(--color-border);
}

.pane-identity {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 8px;
  min-width: 0;
}

.pane-title {
  font-size: var(--font-size-md);
  font-weight: var(--font-weight-semibold);
  color: var(--color-text-primary);
}

.pane-sub {
  font-size: var(--font-size-xs);
  color: var(--color-text-tertiary);
}

.view-tabs {
  width: 260px;
  flex-shrink: 0;
}
</style>
