<script setup lang="ts">
import { computed, shallowRef, watch } from 'vue'
import { NEmpty, NInput, NSelect, NSwitch, NTag, NTooltip } from 'naive-ui'
import { useI18n } from 'vue-i18n'
import AppIcon from '@/components/AppIcon.vue'
import {
  DataScopeType,
  type ApiId,
  type InsightMenuNode,
  type InsightModuleNode,
  type InsightOrgNode,
  type InsightRoleSummary,
  type RolePermissionTrace,
  type UserPermissionTrace,
} from '@/types/api'
import {
  buildColoredOrgTree,
  buildFunctionalPermissionTree,
  idKey,
  isDynamicRoleDataScope,
  type ColoredOrgTreeNode,
  type InsightFocus,
} from '../insightModel'

const props = defineProps<{
  tab: 'detail' | 'dataScope'
  focus: InsightFocus | null
  initialModuleFilter: string
  canInspectMenu: boolean
  overviewModules: InsightModuleNode[]
  overviewMenus: InsightMenuNode[]
  overviewOrgs: InsightOrgNode[]
  overviewRoles: InsightRoleSummary[]
  userTrace: UserPermissionTrace | null
  roleTrace: RolePermissionTrace | null
}>()

const emit = defineEmits<{
  selectMenu: [id: ApiId]
}>()

const { t } = useI18n()

const moduleFilter = shallowRef<string>(props.initialModuleFilter || '__all__')
const menuKeyword = shallowRef('')
const showUngranted = shallowRef(false)

watch(
  () => props.initialModuleFilter,
  (val) => {
    moduleFilter.value = val || '__all__'
  },
)

const moduleOptions = computed(() => [
  { label: t('permissionInsight.detail.moduleAll'), value: '__all__' },
  ...props.overviewModules.map((m) => ({ label: m.title, value: idKey(m.id) })),
  { label: t('menu.moduleUnassigned'), value: '__unassigned__' },
])

const grantedSet = computed(() => {
  if (props.focus?.kind === 'user' && props.userTrace) {
    // 停用账号展示其静态挂载角色分配的权限集（顶部提示暂不生效），方便排障核对。
    const ids = props.userTrace.user.enabled
      ? props.userTrace.effectiveMenuIds
      : props.userTrace.assignedMenuIds
    return new Set(ids.map(idKey))
  }
  if (props.focus?.kind === 'role' && props.roleTrace) {
    return new Set(props.roleTrace.role.menuIds.map(idKey))
  }
  return new Set<string>()
})

const emptyStringSet = new Set<string>()

const roleNamesByMenuId = computed(() => {
  const map = new Map<string, string[]>()
  if (props.focus?.kind === 'user' && props.userTrace) {
    for (const r of props.userTrace.roles) {
      if (!r.enabled) continue
      for (const mid of r.grantedMenuIds) {
        const k = idKey(mid)
        const list = map.get(k)
        if (list) list.push(r.name)
        else map.set(k, [r.name])
      }
    }
  } else if (props.focus?.kind === 'role' && props.roleTrace) {
    for (const mid of props.roleTrace.role.menuIds) {
      map.set(idKey(mid), [props.roleTrace.role.name])
    }
  }
  return map
})

const functionalTree = computed(() =>
  buildFunctionalPermissionTree({
    modules: props.overviewModules,
    menus: props.overviewMenus,
    grantedMenuIds: grantedSet.value,
    exclusiveMenuIds: emptyStringSet,
    highlightedMenuIds: null,
    roleNamesByMenuId: roleNamesByMenuId.value,
    moduleFilter: moduleFilter.value,
    keyword: menuKeyword.value,
    showUngranted: showUngranted.value,
    onlyHighlightedRole: false,
    unassignedLabel: t('menu.moduleUnassigned'),
  }),
)

const ungrantedReason = computed(() => {
  if (props.focus?.kind === 'user' && props.userTrace) {
    if (!props.userTrace.user.enabled) return t('permissionInsight.detail.reasonDisabled')
    if (props.userTrace.user.activeRoleIds.length === 0 && !props.userTrace.user.isSuperAdmin) {
      return t('permissionInsight.detail.reasonNoRole')
    }
  }
  return t('permissionInsight.detail.reasonNotGranted')
})

const roleNameMap = computed(() => new Map(props.overviewRoles.map((r) => [idKey(r.id), r.name])))

const coloredOrgTree = computed<ColoredOrgTreeNode[]>(() => {
  if (props.focus?.kind === 'user' && props.userTrace) {
    return buildColoredOrgTree(
      props.overviewOrgs,
      roleNameMap.value,
      props.userTrace.orgHits,
      props.userTrace.isScopeUnrestricted,
    )
  }
  if (props.focus?.kind === 'role' && props.roleTrace) {
    const r = props.roleTrace.role
    if (r.scopeType === DataScopeType.All) {
      return buildColoredOrgTree(props.overviewOrgs, roleNameMap.value, [], true)
    }
    if (r.scopeType === DataScopeType.Custom) {
      const hits = r.customOrgIds.map((oid) => ({ orgId: oid, sourceRoleIds: [r.id], ruleKinds: ['Custom'] }))
      return buildColoredOrgTree(props.overviewOrgs, roleNameMap.value, hits, false)
    }
    return buildColoredOrgTree(props.overviewOrgs, roleNameMap.value, [], false)
  }
  return []
})

interface FlatOrgRow {
  node: ColoredOrgTreeNode
  depth: number
}

const flatOrgRows = computed<FlatOrgRow[]>(() => {
  const out: FlatOrgRow[] = []
  const walk = (nodes: ColoredOrgTreeNode[], depth: number) => {
    for (const n of nodes) {
      out.push({ node: n, depth })
      walk(n.children, depth + 1)
    }
  }
  walk(coloredOrgTree.value, 0)
  return out
})

function scopeLabel(scopeType?: DataScopeType | null): string {
  if (scopeType === DataScopeType.All) return t('permissionInsight.orgScope.ruleAll')
  if (scopeType === DataScopeType.Org) return t('permissionInsight.orgScope.ruleOrg')
  if (scopeType === DataScopeType.OrgAndChildren) return t('permissionInsight.orgScope.ruleOrgAndChildren')
  if (scopeType === DataScopeType.Self) return t('permissionInsight.orgScope.ruleSelf')
  if (scopeType === DataScopeType.Custom) return t('permissionInsight.orgScope.ruleCustom')
  return t('permissionInsight.orgScope.unconfigured')
}

function ruleKindLabel(rule: string): string {
  if (rule === 'All') return t('permissionInsight.orgScope.ruleAll')
  if (rule === 'Org') return t('permissionInsight.orgScope.ruleOrg')
  if (rule === 'OrgAndChildren') return t('permissionInsight.orgScope.ruleOrgAndChildren')
  if (rule === 'Self') return t('permissionInsight.orgScope.ruleSelf')
  return t('permissionInsight.orgScope.ruleCustom')
}

const scopeSummaryText = computed(() => {
  if (props.focus?.kind === 'user' && props.userTrace) {
    if (props.userTrace.isScopeUnrestricted) return t('permissionInsight.orgScope.allData')
    const rules = new Set(props.userTrace.orgHits.flatMap((h) => h.ruleKinds.map(ruleKindLabel)))
    if (rules.size === 0) {
      return props.userTrace.includeSelf
        ? t('permissionInsight.orgScope.selfOnly')
        : t('permissionInsight.orgScope.unconfigured')
    }
    const base = [...rules].join(' + ')
    return props.userTrace.includeSelf ? `${base}${t('permissionInsight.orgScope.includeSelfSuffix')}` : base
  }
  if (props.focus?.kind === 'role' && props.roleTrace) {
    return scopeLabel(props.roleTrace.role.scopeType)
  }
  return ''
})

const roleDynamicScopeNote = computed<string | null>(() => {
  if (props.focus?.kind !== 'role' || !props.roleTrace) return null
  const scopeType = props.roleTrace.role.scopeType
  if (!isDynamicRoleDataScope(scopeType)) return null
  if (scopeType === DataScopeType.Org) return t('permissionInsight.orgScope.dynamicRoleOrg')
  if (scopeType === DataScopeType.OrgAndChildren) return t('permissionInsight.orgScope.dynamicRoleOrgAndChildren')
  if (scopeType === DataScopeType.Self) return t('permissionInsight.orgScope.dynamicRoleSelf')
  return t('permissionInsight.orgScope.dynamicRoleUnconfigured')
})

function handleMenuClick(id: ApiId) {
  if (props.canInspectMenu) emit('selectMenu', id)
}
</script>

<template>
  <!-- 权限明细 -->
  <div v-if="tab === 'detail'" class="detail-wrap">
    <div class="detail-toolbar">
      <n-select v-model:value="moduleFilter" size="small" :options="moduleOptions" style="width: 150px" />
      <n-input
        v-model:value="menuKeyword"
        size="small"
        clearable
        :placeholder="t('permissionInsight.detail.filterPlaceholder')"
        style="max-width: 280px"
      >
        <template #prefix><AppIcon icon="ph:magnifying-glass" :size="14" /></template>
      </n-input>
      <label class="toggle-wrap">
        <n-switch v-model:value="showUngranted" size="small" />
        <span>{{ t('permissionInsight.detail.showUngranted') }}</span>
      </label>
    </div>

    <div v-if="focus?.kind === 'user' && userTrace && !userTrace.user.enabled" class="inline-note warning">
      {{ t('permissionInsight.detail.disabledAssignedNote', { count: userTrace.assignedMenuIds.length }) }}
    </div>
    <div v-else-if="focus?.kind === 'user' && userTrace?.user.isSuperAdmin" class="inline-note">
      {{ t('permissionInsight.detail.superAdminAll') }}
    </div>

    <n-empty v-if="functionalTree.length === 0" :description="t('permissionInsight.detail.noData')" class="empty-pad" />

    <div v-for="mod in functionalTree" :key="mod.moduleKey" class="mod-section">
      <div class="mod-heading">{{ mod.moduleTitle }}</div>
      <div v-for="(grp, gIdx) in mod.groups" :key="grp.catalog ? idKey(grp.catalog.id) : `root-${gIdx}`" class="cat-block">
        <div v-if="grp.catalog" class="cat-heading">{{ grp.catalog.title }}</div>

        <div v-if="grp.directButtons.length > 0" class="btn-row">
          <n-tooltip v-for="btn in grp.directButtons" :key="idKey(btn.menu.id)" trigger="hover">
            <template #trigger>
              <button
                type="button"
                class="perm-chip"
                :class="{ granted: btn.granted, ungranted: !btn.granted, disabled: !btn.menu.enabled }"
                @click="handleMenuClick(btn.menu.id)"
              >
                <span>{{ btn.menu.title }}</span>
                <span v-if="!btn.menu.enabled" class="sens-tag">{{ t('permissionInsight.graph.disabled') }}</span>
                <span v-if="btn.roleNames.length > 1" class="multi-badge">×{{ btn.roleNames.length }}</span>
              </button>
            </template>
            <div>
              <div class="mono-line">{{ btn.menu.permission || btn.menu.title }}</div>
              <div v-if="!btn.menu.enabled">{{ t('permissionInsight.detail.menuDisabledTip') }}</div>
              <div v-if="btn.granted">
                {{ t('permissionInsight.detail.grantedBy', { roles: btn.roleNames.join('、') || t('user.superAdmin') }) }}
              </div>
              <div v-else>{{ ungrantedReason }}</div>
            </div>
          </n-tooltip>
        </div>

        <div
          v-for="page in grp.pages"
          :key="idKey(page.menu.id)"
          class="page-row"
          :class="{ ungranted: !page.granted, disabled: !page.menu.enabled }"
        >
          <div class="page-row-head">
            <button type="button" class="page-name-btn" @click="handleMenuClick(page.menu.id)">
              <AppIcon v-if="page.menu.icon" :icon="page.menu.icon" :size="14" />
              <span>{{ page.menu.title }}</span>
              <span v-if="page.menu.path" class="page-path">{{ page.menu.path }}</span>
            </button>
            <div class="source-tags">
              <n-tag v-if="!page.menu.enabled" size="tiny" type="error" :bordered="false">
                {{ t('permissionInsight.graph.disabled') }}
              </n-tag>
              <n-tag v-for="rn in page.roleNames" :key="rn" size="tiny" :bordered="false">{{ rn }}</n-tag>
              <n-tag v-if="!page.granted" size="tiny" :bordered="false">{{ t('permissionInsight.detail.ungranted') }}</n-tag>
            </div>
          </div>

          <div v-if="page.buttons.length > 0" class="btn-row">
            <n-tooltip v-for="btn in page.buttons" :key="idKey(btn.menu.id)" trigger="hover">
              <template #trigger>
                <button
                  type="button"
                  class="perm-chip"
                  :class="{ granted: btn.granted, ungranted: !btn.granted, disabled: !btn.menu.enabled }"
                  @click="handleMenuClick(btn.menu.id)"
                >
                  <span>{{ btn.menu.title }}</span>
                  <span v-if="!btn.menu.enabled" class="sens-tag">{{ t('permissionInsight.graph.disabled') }}</span>
                  <span v-if="btn.menu.isHighSensitivity" class="sens-tag">{{ t('permissionInsight.graph.highSens') }}</span>
                  <span v-if="btn.roleNames.length > 1" class="multi-badge">×{{ btn.roleNames.length }}</span>
                </button>
              </template>
              <div>
                <div class="mono-line">{{ btn.menu.permission || btn.menu.title }}</div>
                <div v-if="!btn.menu.enabled">{{ t('permissionInsight.detail.menuDisabledTip') }}</div>
                <div v-if="btn.granted">
                  {{ t('permissionInsight.detail.grantedBy', { roles: btn.roleNames.join('、') || t('user.superAdmin') }) }}
                </div>
                <div v-else>{{ ungrantedReason }}</div>
              </div>
            </n-tooltip>
          </div>
        </div>
      </div>
    </div>
  </div>

  <!-- 数据范围 -->
  <div v-else class="scope-wrap">
    <div class="scope-summary-bar">
      <span class="scope-label">{{ t('permissionInsight.orgScope.effectiveLabel') }}：</span>
      <n-tag size="small" type="primary" :bordered="false">{{ scopeSummaryText }}</n-tag>
    </div>

    <div v-if="roleDynamicScopeNote" class="inline-note">{{ roleDynamicScopeNote }}</div>

    <n-empty v-else-if="flatOrgRows.length === 0" :description="t('permissionInsight.orgScope.empty')" class="empty-pad" />

    <div v-else class="org-list">
      <div
        v-for="item in flatOrgRows"
        :key="idKey(item.node.org.id)"
        class="org-row"
        :class="{ visible: item.node.visible }"
        :style="{ paddingLeft: `${item.depth * 20 + 12}px` }"
      >
        <span class="org-dot" :class="{ lit: item.node.visible }" />
        <span class="org-name">{{ item.node.org.name }}</span>
        <span class="org-code">{{ item.node.org.code }}</span>
        <div class="org-right">
          <span v-if="item.node.hitRoles.length > 0" class="org-source">
            {{ item.node.hitRoles.join('、') }} · {{ item.node.ruleKinds.map(ruleKindLabel).join(' / ') }}
          </span>
          <n-tag v-if="item.node.visible" size="tiny" type="success" :bordered="false">
            {{ t('permissionInsight.orgScope.visible') }}
          </n-tag>
          <span v-else class="org-hidden-text">{{ t('permissionInsight.orgScope.hidden') }}</span>
        </div>
      </div>
    </div>
  </div>
</template>

<style scoped>
.detail-wrap,
.scope-wrap {
  display: flex;
  flex-direction: column;
  gap: 12px;
}

.detail-toolbar {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 10px;
}

.toggle-wrap {
  display: inline-flex;
  align-items: center;
  gap: 6px;
  font-size: var(--font-size-sm);
  color: var(--color-text-secondary);
  cursor: pointer;
}

.inline-note {
  font-size: var(--font-size-xs);
  color: var(--color-text-secondary);
  padding: 6px 10px;
  border-radius: var(--radius-sm);
  background: var(--color-fill);
}

.inline-note.warning {
  background: var(--color-warning-bg);
  color: var(--color-warning);
}

.empty-pad {
  padding: 48px 0;
}

.mod-section {
  display: flex;
  flex-direction: column;
  gap: 8px;
}

.mod-heading {
  font-size: var(--font-size-xs);
  font-weight: var(--font-weight-semibold);
  color: var(--color-text-tertiary);
}

.cat-block {
  display: flex;
  flex-direction: column;
  gap: 6px;
}

.cat-heading {
  font-size: var(--font-size-sm);
  font-weight: var(--font-weight-medium);
  color: var(--color-text-secondary);
}

.page-row {
  display: flex;
  flex-direction: column;
  gap: 8px;
  padding: 10px 12px;
  border-radius: var(--radius-md);
  border: 1px solid var(--color-border);
  background: var(--color-bg-elevated);
}

.page-row.ungranted,
.page-row.disabled {
  border-style: dashed;
  opacity: 0.65;
}

.page-row-head {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 8px;
  flex-wrap: wrap;
}

.page-name-btn {
  display: inline-flex;
  align-items: center;
  gap: 6px;
  border: none;
  background: transparent;
  padding: 0;
  color: var(--color-text-primary);
  font-size: var(--font-size-base);
  font-weight: var(--font-weight-medium);
  cursor: pointer;
}

.page-name-btn:hover {
  color: var(--color-primary);
}

.page-path {
  font-size: var(--font-size-xs);
  font-family: var(--font-family-mono);
  color: var(--color-text-tertiary);
  font-weight: normal;
}

.source-tags {
  display: flex;
  flex-wrap: wrap;
  gap: 4px;
}

.btn-row {
  display: flex;
  flex-wrap: wrap;
  gap: 6px;
}

.perm-chip {
  display: inline-flex;
  align-items: center;
  gap: 4px;
  padding: 3px 8px;
  border-radius: var(--radius-sm);
  border: 1px solid var(--color-border);
  background: var(--color-fill);
  color: var(--color-text-primary);
  font-size: var(--font-size-xs);
  cursor: pointer;
}

.perm-chip.granted {
  border-color: var(--color-primary);
  background: var(--color-primary-light);
  color: var(--color-primary);
}

.perm-chip.ungranted,
.perm-chip.disabled {
  border-style: dashed;
  background: transparent;
  color: var(--color-text-tertiary);
}

.perm-chip.disabled {
  opacity: 0.65;
}

.multi-badge {
  font-size: 10px;
  font-family: var(--font-family-mono);
  opacity: 0.8;
}

.sens-tag {
  font-size: 10px;
  padding: 0 4px;
  border-radius: 4px;
  background: var(--color-danger-bg);
  color: var(--color-danger);
}

.mono-line {
  font-family: var(--font-family-mono);
  font-size: var(--font-size-xs);
}

.scope-summary-bar {
  display: flex;
  align-items: center;
  gap: 8px;
  padding: 8px 12px;
  border-radius: var(--radius-md);
  background: var(--color-fill);
}

.scope-label {
  font-size: var(--font-size-sm);
  color: var(--color-text-secondary);
}

.org-list {
  display: flex;
  flex-direction: column;
  gap: 3px;
}

.org-row {
  display: flex;
  align-items: center;
  gap: 8px;
  padding: 8px 12px;
  border-radius: var(--radius-sm);
  color: var(--color-text-tertiary);
}

.org-row.visible {
  background: var(--color-success-bg);
  color: var(--color-text-primary);
}

.org-dot {
  width: 7px;
  height: 7px;
  border-radius: 50%;
  background: var(--color-border-strong);
  flex-shrink: 0;
}

.org-dot.lit {
  background: var(--color-success);
}

.org-name {
  font-size: var(--font-size-sm);
  font-weight: var(--font-weight-medium);
}

.org-code {
  font-size: var(--font-size-xs);
  font-family: var(--font-family-mono);
  color: var(--color-text-tertiary);
}

.org-right {
  margin-left: auto;
  display: flex;
  align-items: center;
  gap: 8px;
}

.org-source {
  font-size: var(--font-size-xs);
  color: var(--color-text-secondary);
}

.org-hidden-text {
  font-size: var(--font-size-xs);
  color: var(--color-text-tertiary);
}
</style>
