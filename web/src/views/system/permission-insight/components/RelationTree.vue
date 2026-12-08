<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { NButton, NEmpty, NTag, NTooltip } from 'naive-ui'
import { useI18n } from 'vue-i18n'
import AppIcon from '@/components/AppIcon.vue'
import {
  DataScopeType,
  type ApiId,
  type InsightMenuNode,
  type InsightModuleNode,
  type InsightUserItem,
  type MenuPermissionTrace,
  type RolePermissionTrace,
  type UserPermissionTrace,
} from '@/types/api'
import {
  buildEnabledActionMenuSet,
  buildRoleMenuGroups,
  computeHolderTruncation,
  countEffectiveRoleMenus,
  idKey,
  type InsightFocus,
  type RoleMenuModuleBranch,
} from '../insightModel'

const props = defineProps<{
  focus: InsightFocus | null
  canInspectUser: boolean
  canInspectRole: boolean
  canInspectMenu: boolean
  overviewModules: InsightModuleNode[]
  overviewMenus: InsightMenuNode[]
  userTrace: UserPermissionTrace | null
  roleTrace: RolePermissionTrace | null
  menuTrace: MenuPermissionTrace | null
}>()

const emit = defineEmits<{
  selectUser: [id: ApiId]
  selectRole: [id: ApiId]
  selectMenu: [id: ApiId]
  openDetailModule: [moduleKey: string]
}>()

const { t, locale } = useI18n()

function formatExpiry(iso: string | null | undefined): string {
  if (!iso) return ''
  const ms = Date.parse(iso)
  if (Number.isNaN(ms)) return iso
  return new Date(ms).toLocaleString(locale.value || undefined, {
    year: 'numeric',
    month: '2-digit',
    day: '2-digit',
    hour: '2-digit',
    minute: '2-digit',
    hour12: false,
  })
}

// 展开中的分支键集合（角色分支或模块分支）
const expandedKeys = ref<Set<string>>(new Set())

watch(
  () => [props.focus?.kind, idKey(props.focus?.id), props.userTrace, props.roleTrace] as const,
  () => {
    const next = new Set<string>()
    if (props.focus?.kind === 'user' && props.userTrace) {
      const roles = props.userTrace.roles
      if (roles.length <= 2) {
        for (const r of roles) next.add(`role:${idKey(r.roleId)}`)
      } else {
        const firstActive = roles.find((r) => r.enabled) ?? roles[0]
        if (firstActive) next.add(`role:${idKey(firstActive.roleId)}`)
      }
    } else if (props.focus?.kind === 'role' && props.roleTrace) {
      const firstMod = roleModuleBranches.value[0]
      if (firstMod) next.add(`rmod:${firstMod.moduleKey}`)
    }
    expandedKeys.value = next
  },
  { immediate: true },
)

function toggleKey(key: string) {
  const next = new Set(expandedKeys.value)
  if (next.has(key)) next.delete(key)
  else next.add(key)
  expandedKeys.value = next
}

function isExpanded(key: string): boolean {
  return expandedKeys.value.has(key)
}

function scopeLabel(scopeType?: DataScopeType | null): string {
  if (scopeType === DataScopeType.All) return t('role.scope.all')
  if (scopeType === DataScopeType.Org) return t('role.scope.org')
  if (scopeType === DataScopeType.OrgAndChildren) return t('role.scope.orgAndChildren')
  if (scopeType === DataScopeType.Self) return t('role.scope.self')
  if (scopeType === DataScopeType.Custom) return t('role.scope.custom')
  return t('role.scope.unconfigured')
}

// ── 用户模式数据派生 ──
const userMenuSourceRoles = computed(() => {
  const map = new Map<string, string[]>()
  if (!props.userTrace) return map
  for (const r of props.userTrace.roles) {
    if (!r.enabled) continue
    for (const mid of r.grantedMenuIds) {
      const k = idKey(mid)
      const list = map.get(k)
      if (list) list.push(r.name)
      else map.set(k, [r.name])
    }
  }
  return map
})

interface UserRoleBranch {
  roleId: ApiId
  key: string
  name: string
  code: string
  enabled: boolean
  expiresAt?: string | null
  scopeType?: DataScopeType | null
  grantedCount: number
  modules: RoleMenuModuleBranch[]
}

const enabledActionMenuIds = computed(() => buildEnabledActionMenuSet(props.overviewMenus))

const userRoleBranches = computed<UserRoleBranch[]>(() => {
  if (!props.userTrace) return []
  return props.userTrace.roles.map((r) => ({
    roleId: r.roleId,
    key: `role:${idKey(r.roleId)}`,
    name: r.name,
    code: r.code,
    enabled: r.enabled,
    expiresAt: r.expiresAt ?? null,
    scopeType: r.scopeType,
    grantedCount: countEffectiveRoleMenus(r.grantedMenuIds, enabledActionMenuIds.value),
    modules: buildRoleMenuGroups(
      props.overviewModules,
      props.overviewMenus,
      new Set(r.grantedMenuIds.map(idKey)),
      t('menu.moduleUnassigned'),
    ),
  }))
})

const superAdminModules = computed<RoleMenuModuleBranch[]>(() => {
  if (!props.userTrace?.user.isSuperAdmin) return []
  return buildRoleMenuGroups(
    props.overviewModules,
    props.overviewMenus,
    enabledActionMenuIds.value,
    t('menu.moduleUnassigned'),
  )
})

// ── 角色模式数据派生 ──
const roleModuleBranches = computed<RoleMenuModuleBranch[]>(() => {
  if (!props.roleTrace) return []
  return buildRoleMenuGroups(
    props.overviewModules,
    props.overviewMenus,
    new Set(props.roleTrace.role.menuIds.map(idKey)),
    t('menu.moduleUnassigned'),
  )
})

const roleHolderTruncation = computed(() =>
  props.roleTrace
    ? computeHolderTruncation(
        props.roleTrace.totalHolderCount,
        props.roleTrace.hiddenHolderCount,
        props.roleTrace.holders.length,
      )
    : { visibleTotal: 0, truncated: false },
)

// ── 菜单/按钮反查数据派生 ──
interface ReverseRoleBranch {
  id: ApiId
  name: string
  code: string
  enabled: boolean
  scopeType?: DataScopeType | null
  activeHolderCount: number
  holders: InsightUserItem[]
}

const menuReverseBranches = computed<ReverseRoleBranch[]>(() => {
  if (!props.menuTrace) return []
  return props.menuTrace.grantingRoles.map((r) => {
    const rk = idKey(r.id)
    const holders = props.menuTrace!.holders.filter(
      (u) =>
        u.activeRoleIds.some((id) => idKey(id) === rk) ||
        u.disabledRoleIds.some((id) => idKey(id) === rk),
    )
    return {
      id: r.id,
      name: r.name,
      code: r.code,
      enabled: r.enabled,
      scopeType: r.scopeType,
      activeHolderCount: r.activeHolderCount,
      holders,
    }
  })
})

const menuHolderTruncation = computed(() =>
  props.menuTrace
    ? computeHolderTruncation(
        props.menuTrace.totalActiveHolderCount,
        props.menuTrace.hiddenHolderCount,
        props.menuTrace.holders.length,
      )
    : { visibleTotal: 0, truncated: false },
)

const canExpandAllUserRoles = computed(() => (props.userTrace?.roles.length ?? 0) > 1)
const allUserRolesExpanded = computed(
  () =>
    canExpandAllUserRoles.value &&
    userRoleBranches.value.every((r) => expandedKeys.value.has(r.key)),
)

function toggleAllUserRoles() {
  if (allUserRolesExpanded.value) {
    expandedKeys.value = new Set()
  } else {
    expandedKeys.value = new Set(userRoleBranches.value.map((r) => r.key))
  }
}

const canExpandAllRoleMods = computed(() => roleModuleBranches.value.length > 1)
const allRoleModsExpanded = computed(
  () =>
    canExpandAllRoleMods.value &&
    roleModuleBranches.value.every((m) => expandedKeys.value.has(`rmod:${m.moduleKey}`)),
)

function toggleAllRoleMods() {
  if (allRoleModsExpanded.value) {
    expandedKeys.value = new Set()
  } else {
    expandedKeys.value = new Set(roleModuleBranches.value.map((m) => `rmod:${m.moduleKey}`))
  }
}

function menuRoleTooltip(menuId: ApiId): string {
  const roles = userMenuSourceRoles.value.get(idKey(menuId)) ?? []
  if (roles.length > 1) {
    return t('permissionInsight.graph.sharedByRoles', { roles: roles.join('、') })
  }
  return t('permissionInsight.graph.soleRoleTip')
}

function sharedCount(menuId: ApiId): number {
  return (userMenuSourceRoles.value.get(idKey(menuId)) ?? []).length
}

function goUser(id: ApiId) {
  if (props.canInspectUser) emit('selectUser', id)
}

function goRole(id: ApiId) {
  if (props.canInspectRole) emit('selectRole', id)
}

function goMenu(id: ApiId) {
  if (props.canInspectMenu) emit('selectMenu', id)
}
</script>

<template>
  <div class="tree-canvas">
    <n-empty v-if="!focus" :description="t('permissionInsight.graph.pickEmpty')" class="empty-pad" />

    <!-- ═══ 1. 查用户关系树：用户 ──→ 角色 ──→ 模块 / 页面 / 按钮 ═══ -->
    <template v-else-if="focus.kind === 'user' && userTrace">
      <div v-if="canExpandAllUserRoles" class="canvas-actions">
        <n-button size="tiny" quaternary @click="toggleAllUserRoles">
          {{ allUserRolesExpanded ? t('permissionInsight.collapseAll') : t('permissionInsight.expandAll') }}
        </n-button>
      </div>

      <div class="rtree-root-row">
        <!-- 根节点：用户 -->
        <div class="node-box root-node" :class="{ disabled: !userTrace.user.enabled }">
          <div class="node-head">
            <AppIcon icon="ph:user-circle-duotone" :size="18" class="node-icon primary" />
            <span class="node-title">{{ userTrace.user.name }}</span>
          </div>
          <div class="node-sub">
            {{ userTrace.user.account }}
            <span v-if="userTrace.user.orgName"> · {{ userTrace.user.orgName }}</span>
          </div>
        </div>

        <div class="rtree-stem" />

        <!-- 第 2 层：角色分支 -->
        <div class="rtree-children">
          <!-- 超管节点（当为超管时明确呈现全量分支，避免空状态） -->
          <div v-if="userTrace.user.isSuperAdmin" class="rtree-branch">
            <div class="branch-row">
              <div class="node-box super-node">
                <div class="node-head">
                  <AppIcon icon="ph:shield-check-duotone" :size="16" class="node-icon warning" />
                  <span class="node-title">{{ t('permissionInsight.graph.superAdminNode') }}</span>
                </div>
                <div class="node-sub">{{ t('permissionInsight.graph.superAdminScope') }}</div>
              </div>

              <template v-if="superAdminModules.length > 0">
                <div class="rtree-stem" />
                <div class="rtree-children">
                  <div v-for="mod in superAdminModules" :key="mod.moduleKey" class="rtree-branch">
                    <button
                      type="button"
                      class="node-box leaf-action-node"
                      @click="emit('openDetailModule', mod.moduleKey)"
                    >
                      <span class="node-title">{{ mod.moduleTitle }}</span>
                      <span class="node-meta">
                        {{ t('permissionInsight.graph.modulesCount', { pages: mod.pageCount, buttons: mod.buttonCount }) }}
                      </span>
                    </button>
                  </div>
                </div>
              </template>
            </div>
          </div>

          <!-- 无角色普通用户 -->
          <div v-if="!userTrace.user.isSuperAdmin && userRoleBranches.length === 0" class="rtree-branch">
            <div class="node-box empty-node">
              <div class="node-title">{{ t('permissionInsight.graph.noRolesNode') }}</div>
              <div class="node-sub">{{ t('permissionInsight.graph.noRolesSub') }}</div>
            </div>
          </div>

          <!-- 每个挂载角色 -->
          <div v-for="role in userRoleBranches" :key="role.key" class="rtree-branch">
            <div class="branch-row">
              <div class="node-box role-node" :class="{ disabled: !role.enabled }">
                <button type="button" class="role-toggle-btn" @click="toggleKey(role.key)">
                  <span class="chevron">{{ isExpanded(role.key) ? '▾' : '▸' }}</span>
                  <AppIcon icon="ph:shield-check-duotone" :size="15" class="node-icon primary" />
                  <span class="node-title">{{ role.name }}</span>
                </button>
                <div class="role-node-right">
                  <n-tag size="tiny" :bordered="false">{{ scopeLabel(role.scopeType) }}</n-tag>
                  <n-tag v-if="role.expiresAt" size="tiny" type="warning" :bordered="false">
                    {{ t('permissionInsight.tempRoleUntil', { time: formatExpiry(role.expiresAt) }) }}
                  </n-tag>
                  <n-tag v-if="!role.enabled" size="tiny" type="error" :bordered="false">
                    {{ t('permissionInsight.graph.disabled') }}
                  </n-tag>
                  <span class="node-meta">{{ t('permissionInsight.sidebar.permsCount', { count: role.grantedCount }) }}</span>
                  <n-button
                    v-if="canInspectRole"
                    text
                    size="tiny"
                    :title="t('permissionInsight.graph.viewRole')"
                    @click.stop="goRole(role.roleId)"
                  >
                    <AppIcon icon="ph:arrow-square-out-duotone" :size="14" />
                  </n-button>
                </div>
              </div>

              <!-- 展开后的模块 → 页面 / 按钮 -->
              <template v-if="isExpanded(role.key)">
                <div class="rtree-stem" />
                <div class="rtree-children">
                  <div v-if="role.modules.length === 0" class="rtree-branch">
                    <div class="node-box empty-node">{{ t('permissionInsight.graph.noGrantsNode') }}</div>
                  </div>
                  <div v-for="mod in role.modules" :key="mod.moduleKey" class="rtree-branch">
                    <div class="mod-card">
                      <div class="mod-card-head">
                        <span class="mod-card-title">{{ mod.moduleTitle }}</span>
                        <span class="node-meta">
                          {{ t('permissionInsight.graph.modulesCount', { pages: mod.pageCount, buttons: mod.buttonCount }) }}
                        </span>
                      </div>

                      <div v-if="mod.directButtons.length > 0" class="pill-wrap">
                        <n-tooltip v-for="btn in mod.directButtons" :key="idKey(btn.id)" trigger="hover">
                          <template #trigger>
                            <button
                              type="button"
                              class="leaf-pill"
                              :class="{ disabled: !btn.enabled }"
                              @click="goMenu(btn.id)"
                            >
                              <span>{{ btn.title }}</span>
                              <span v-if="!btn.enabled" class="disabled-tag">{{ t('permissionInsight.graph.disabled') }}</span>
                              <span v-if="sharedCount(btn.id) > 1" class="shared-mark">×{{ sharedCount(btn.id) }}</span>
                            </button>
                          </template>
                          <div>
                            <div class="mono-tip">{{ btn.permission || btn.title }}</div>
                            <div>{{ menuRoleTooltip(btn.id) }}</div>
                          </div>
                        </n-tooltip>
                      </div>

                      <div v-for="page in mod.pages" :key="idKey(page.menu.id)" class="leaf-page-row">
                        <button
                          type="button"
                          class="leaf-page-btn"
                          :class="{ disabled: !page.menu.enabled }"
                          @click="goMenu(page.menu.id)"
                        >
                          <AppIcon v-if="page.menu.icon" :icon="page.menu.icon" :size="14" />
                          <span>{{ page.menu.title }}</span>
                          <n-tag v-if="!page.menu.enabled" size="tiny" type="error" :bordered="false">
                            {{ t('permissionInsight.graph.disabled') }}
                          </n-tag>
                          <span v-if="sharedCount(page.menu.id) > 1" class="shared-mark">×{{ sharedCount(page.menu.id) }}</span>
                        </button>
                        <div v-if="page.buttons.length > 0" class="pill-wrap">
                          <n-tooltip v-for="btn in page.buttons" :key="idKey(btn.id)" trigger="hover">
                            <template #trigger>
                              <button
                                type="button"
                                class="leaf-pill"
                                :class="{ sensitive: btn.isHighSensitivity, disabled: !btn.enabled }"
                                @click="goMenu(btn.id)"
                              >
                                <span>{{ btn.title }}</span>
                                <span v-if="!btn.enabled" class="disabled-tag">{{ t('permissionInsight.graph.disabled') }}</span>
                                <span v-if="sharedCount(btn.id) > 1" class="shared-mark">×{{ sharedCount(btn.id) }}</span>
                              </button>
                            </template>
                            <div>
                              <div class="mono-tip">{{ btn.permission || btn.title }}</div>
                              <div>{{ menuRoleTooltip(btn.id) }}</div>
                            </div>
                          </n-tooltip>
                        </div>
                      </div>
                    </div>
                  </div>
                </div>
              </template>
            </div>
          </div>
        </div>
      </div>
    </template>

    <!-- ═══ 2. 查角色关系树：角色 ──→ [持有用户 | 授予模块与权限] ═══ -->
    <template v-else-if="focus.kind === 'role' && roleTrace">
      <div v-if="canExpandAllRoleMods" class="canvas-actions">
        <n-button size="tiny" quaternary @click="toggleAllRoleMods">
          {{ allRoleModsExpanded ? t('permissionInsight.collapseAll') : t('permissionInsight.expandAll') }}
        </n-button>
      </div>

      <div class="rtree-root-row">
        <div class="node-box root-node" :class="{ disabled: !roleTrace.role.enabled }">
          <div class="node-head">
            <AppIcon icon="ph:shield-check-duotone" :size="18" class="node-icon primary" />
            <span class="node-title">{{ roleTrace.role.name }}</span>
          </div>
          <div class="node-sub">{{ roleTrace.role.code }} · {{ scopeLabel(roleTrace.role.scopeType) }}</div>
        </div>

        <div class="rtree-stem" />

        <div class="rtree-children">
          <!-- 分支 A：持有用户 -->
          <div class="rtree-branch">
            <div class="group-card">
              <div class="mod-card-head">
                <span class="mod-card-title">
                  {{ t('permissionInsight.graph.holdersTitle', { count: roleTrace.totalHolderCount }) }}
                </span>
                <span v-if="roleTrace.hiddenHolderCount > 0" class="footnote-inline">
                  {{ t('permissionInsight.graph.hiddenHoldersExtra', { count: roleTrace.hiddenHolderCount }) }}
                </span>
              </div>

              <div v-if="roleTrace.holders.length === 0" class="empty-inline">
                {{ t('permissionInsight.graph.noHoldersNode') }}
              </div>
              <div v-else class="pill-wrap">
                <button
                  v-for="u in roleTrace.holders"
                  :key="idKey(u.id)"
                  type="button"
                  class="user-pill"
                  :class="{ disabled: !u.enabled }"
                  @click="goUser(u.id)"
                >
                  <AppIcon icon="ph:user-circle-duotone" :size="14" />
                  <span>{{ u.name }}</span>
                  <span class="pill-account">{{ u.account }}</span>
                </button>
              </div>
              <div v-if="roleHolderTruncation.truncated" class="footnote-inline">
                {{
                  t('permissionInsight.graph.truncatedHoldersNote', {
                    shown: roleTrace.holders.length,
                    total: roleHolderTruncation.visibleTotal,
                  })
                }}
              </div>
            </div>
          </div>

          <!-- 分支 B：授予的功能模块 -->
          <div v-if="roleModuleBranches.length === 0" class="rtree-branch">
            <div class="node-box empty-node">{{ t('permissionInsight.graph.noGrantsNode') }}</div>
          </div>
          <div v-for="mod in roleModuleBranches" :key="mod.moduleKey" class="rtree-branch">
            <div class="mod-card">
              <button type="button" class="mod-toggle-head" @click="toggleKey(`rmod:${mod.moduleKey}`)">
                <span class="chevron">{{ isExpanded(`rmod:${mod.moduleKey}`) ? '▾' : '▸' }}</span>
                <span class="mod-card-title">{{ mod.moduleTitle }}</span>
                <span class="node-meta">
                  {{ t('permissionInsight.graph.modulesCount', { pages: mod.pageCount, buttons: mod.buttonCount }) }}
                </span>
              </button>

              <template v-if="isExpanded(`rmod:${mod.moduleKey}`)">
                <div v-if="mod.directButtons.length > 0" class="pill-wrap">
                  <button
                    v-for="btn in mod.directButtons"
                    :key="idKey(btn.id)"
                    type="button"
                    class="leaf-pill"
                    :class="{ disabled: !btn.enabled }"
                    @click="goMenu(btn.id)"
                  >
                    <span>{{ btn.title }}</span>
                    <span v-if="!btn.enabled" class="disabled-tag">{{ t('permissionInsight.graph.disabled') }}</span>
                  </button>
                </div>

                <div v-for="page in mod.pages" :key="idKey(page.menu.id)" class="leaf-page-row">
                  <button
                    type="button"
                    class="leaf-page-btn"
                    :class="{ disabled: !page.menu.enabled }"
                    @click="goMenu(page.menu.id)"
                  >
                    <AppIcon v-if="page.menu.icon" :icon="page.menu.icon" :size="14" />
                    <span>{{ page.menu.title }}</span>
                    <n-tag v-if="!page.menu.enabled" size="tiny" type="error" :bordered="false">
                      {{ t('permissionInsight.graph.disabled') }}
                    </n-tag>
                  </button>
                  <div v-if="page.buttons.length > 0" class="pill-wrap">
                    <button
                      v-for="btn in page.buttons"
                      :key="idKey(btn.id)"
                      type="button"
                      class="leaf-pill"
                      :class="{ sensitive: btn.isHighSensitivity, disabled: !btn.enabled }"
                      @click="goMenu(btn.id)"
                    >
                      <span>{{ btn.title }}</span>
                      <span v-if="!btn.enabled" class="disabled-tag">{{ t('permissionInsight.graph.disabled') }}</span>
                    </button>
                  </div>
                </div>
              </template>
            </div>
          </div>
        </div>
      </div>
    </template>

    <!-- ═══ 3. 反查权限关系树：菜单/按钮 ──→ 授予角色 ──→ 持有用户 ═══ -->
    <template v-else-if="focus.kind === 'menu' && menuTrace">
      <div class="rtree-root-row">
        <div class="node-box root-node" :class="{ disabled: !menuTrace.menu.enabled }">
          <div class="node-head">
            <AppIcon icon="ph:check-square-offset-duotone" :size="18" class="node-icon primary" />
            <span class="node-title">{{ menuTrace.menu.title }}</span>
          </div>
          <div v-if="menuTrace.menu.permission || menuTrace.menu.path" class="node-sub mono-tip">
            {{ menuTrace.menu.permission || menuTrace.menu.path }}
          </div>
        </div>

        <div class="rtree-stem" />

        <div class="rtree-children">
          <div v-if="menuReverseBranches.length === 0" class="rtree-branch">
            <div class="node-box empty-node">{{ t('permissionInsight.graph.noGrantingRoles') }}</div>
          </div>

          <div v-for="role in menuReverseBranches" :key="idKey(role.id)" class="rtree-branch">
            <div class="branch-row">
              <button
                type="button"
                class="node-box role-node clickable"
                :class="{ disabled: !role.enabled }"
                @click="goRole(role.id)"
              >
                <div class="node-head">
                  <AppIcon icon="ph:shield-check-duotone" :size="15" class="node-icon primary" />
                  <span class="node-title">{{ role.name }}</span>
                  <n-tag v-if="!role.enabled" size="tiny" type="error" :bordered="false">
                    {{ t('permissionInsight.graph.disabled') }}
                  </n-tag>
                </div>
                <div class="node-sub">
                  {{ scopeLabel(role.scopeType) }} · {{ t('permissionInsight.sidebar.holdersCount', { count: role.activeHolderCount }) }}
                </div>
              </button>

              <div class="rtree-stem" />

              <div class="rtree-children">
                <div class="rtree-branch">
                  <div v-if="role.holders.length === 0" class="node-box empty-node">
                    {{ t('permissionInsight.graph.noHoldersNode') }}
                  </div>
                  <div v-else class="holder-group-box">
                    <button
                      v-for="u in role.holders"
                      :key="idKey(u.id)"
                      type="button"
                      class="user-pill"
                      :class="{ disabled: !u.enabled }"
                      @click="goUser(u.id)"
                    >
                      <AppIcon icon="ph:user-circle-duotone" :size="14" />
                      <span>{{ u.name }}</span>
                      <span class="pill-account">{{ u.account }}</span>
                    </button>
                  </div>
                </div>
              </div>
            </div>
          </div>
        </div>
      </div>

      <div
        v-if="menuTrace.superAdminCount > 0 || menuTrace.hiddenHolderCount > 0 || menuHolderTruncation.truncated"
        class="tree-footnotes"
      >
        <span v-if="menuTrace.superAdminCount > 0">
          {{ t('permissionInsight.graph.superAdminExtra', { count: menuTrace.superAdminCount }) }}
        </span>
        <span v-if="menuTrace.hiddenHolderCount > 0">
          {{ t('permissionInsight.graph.hiddenHoldersExtra', { count: menuTrace.hiddenHolderCount }) }}
        </span>
        <span v-if="menuHolderTruncation.truncated">
          {{
            t('permissionInsight.graph.truncatedHoldersNote', {
              shown: menuTrace.holders.length,
              total: menuHolderTruncation.visibleTotal,
            })
          }}
        </span>
      </div>
    </template>
  </div>
</template>

<style scoped>
.tree-canvas {
  display: flex;
  flex-direction: column;
  gap: 12px;
  overflow-x: auto;
  padding: 6px 4px 16px;
}

.empty-pad {
  padding: 56px 0;
}

.canvas-actions {
  display: flex;
  justify-content: flex-end;
}

/* ── 纯 CSS 横向正交树连接线 ── */
.rtree-root-row,
.branch-row {
  display: flex;
  align-items: flex-start;
}

.rtree-stem {
  width: 22px;
  height: 22px;
  flex-shrink: 0;
  border-bottom: 1.5px solid var(--color-border-strong);
}

.rtree-children {
  display: flex;
  flex-direction: column;
  min-width: 0;
}

.rtree-branch {
  position: relative;
  padding: 0 0 12px 22px;
}

.rtree-branch:last-child {
  padding-bottom: 0;
}

/* 水平分支线：锚定在节点头部高度 22px 处 */
.rtree-branch::after {
  content: '';
  position: absolute;
  left: 0;
  top: 22px;
  width: 22px;
  border-top: 1.5px solid var(--color-border-strong);
}

/* 垂直主干线 */
.rtree-branch::before {
  content: '';
  position: absolute;
  left: 0;
  top: 0;
  bottom: 0;
  border-left: 1.5px solid var(--color-border-strong);
}

.rtree-branch:first-child::before {
  top: 22px;
}

.rtree-branch:last-child::before {
  bottom: auto;
  height: 22px;
}

.rtree-branch:only-child::before {
  display: none;
}

/* ── 节点卡片 ── */
.node-box {
  display: flex;
  flex-direction: column;
  gap: 3px;
  padding: 10px 14px;
  border-radius: var(--radius-md);
  border: 1px solid var(--color-border);
  background: var(--color-bg-elevated);
  min-width: 170px;
  max-width: 280px;
  flex-shrink: 0;
  text-align: left;
}

.root-node {
  border-color: var(--color-primary);
  background: var(--color-primary-light);
}

.super-node {
  border-color: var(--color-warning);
  background: var(--color-warning-bg);
}

.empty-node {
  border-style: dashed;
  color: var(--color-text-tertiary);
  font-size: var(--font-size-sm);
}

.role-node {
  flex-direction: row;
  align-items: center;
  justify-content: space-between;
  gap: 10px;
  min-width: 240px;
  max-width: 340px;
  padding: 8px 12px;
}

.role-node.clickable {
  flex-direction: column;
  align-items: flex-start;
  cursor: pointer;
}

.role-node.clickable:hover,
.leaf-action-node:hover {
  border-color: var(--color-primary);
  background: var(--color-primary-light);
}

.leaf-action-node {
  flex-direction: row;
  align-items: center;
  justify-content: space-between;
  gap: 12px;
  min-width: 230px;
  cursor: pointer;
}

.node-box.disabled {
  border-style: dashed;
  opacity: 0.65;
}

.node-head {
  display: flex;
  align-items: center;
  gap: 6px;
}

.node-icon.primary {
  color: var(--color-primary);
}

.node-icon.warning {
  color: var(--color-warning);
}

.node-title {
  font-size: var(--font-size-base);
  font-weight: var(--font-weight-semibold);
  color: var(--color-text-primary);
}

.node-sub {
  font-size: var(--font-size-xs);
  color: var(--color-text-secondary);
  word-break: break-all;
}

.node-meta {
  font-size: var(--font-size-xs);
  color: var(--color-text-tertiary);
  white-space: nowrap;
}

.role-toggle-btn {
  display: inline-flex;
  align-items: center;
  gap: 6px;
  border: none;
  background: transparent;
  padding: 0;
  cursor: pointer;
  text-align: left;
}

.role-node-right {
  display: inline-flex;
  align-items: center;
  gap: 6px;
  flex-shrink: 0;
}

.chevron {
  font-size: 11px;
  color: var(--color-text-tertiary);
  width: 12px;
  text-align: center;
}

/* ── 叶子模块与权限胶囊 ── */
.mod-card,
.group-card {
  display: flex;
  flex-direction: column;
  gap: 8px;
  padding: 10px 12px;
  border-radius: var(--radius-md);
  border: 1px solid var(--color-border);
  background: var(--color-bg-elevated);
  min-width: 300px;
  max-width: 560px;
}

.mod-card-head {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 8px;
}

.mod-toggle-head {
  display: flex;
  align-items: center;
  gap: 6px;
  width: 100%;
  border: none;
  background: transparent;
  padding: 0;
  cursor: pointer;
  text-align: left;
}

.mod-toggle-head .node-meta {
  margin-left: auto;
}

.mod-card-title {
  font-size: var(--font-size-sm);
  font-weight: var(--font-weight-semibold);
  color: var(--color-text-primary);
}

.leaf-page-row {
  display: flex;
  flex-direction: column;
  gap: 5px;
  padding-top: 6px;
  border-top: 1px solid var(--color-border);
}

.leaf-page-btn {
  display: inline-flex;
  align-items: center;
  gap: 6px;
  align-self: flex-start;
  border: none;
  background: transparent;
  padding: 0;
  font-size: var(--font-size-sm);
  font-weight: var(--font-weight-medium);
  color: var(--color-text-primary);
  cursor: pointer;
}

.leaf-page-btn:hover {
  color: var(--color-primary);
}

.leaf-page-btn.disabled {
  opacity: 0.65;
}

.pill-wrap,
.holder-group-box {
  display: flex;
  flex-wrap: wrap;
  gap: 6px;
}

.holder-group-box {
  padding: 8px 10px;
  border-radius: var(--radius-md);
  border: 1px solid var(--color-border);
  background: var(--color-bg-elevated);
  max-width: 480px;
}

.leaf-pill,
.user-pill {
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
  transition: border-color var(--motion-duration-feedback) var(--motion-ease-standard),
    color var(--motion-duration-feedback) var(--motion-ease-standard);
}

.leaf-pill:hover,
.user-pill:hover {
  border-color: var(--color-primary);
  color: var(--color-primary);
  background: var(--color-primary-light);
}

.leaf-pill.sensitive {
  border-color: var(--color-danger);
}

.leaf-pill.disabled,
.user-pill.disabled {
  border-style: dashed;
  opacity: 0.6;
}

.disabled-tag {
  font-size: 10px;
  padding: 0 4px;
  border-radius: 4px;
  background: var(--color-danger-bg);
  color: var(--color-danger);
}

.pill-account {
  font-family: var(--font-family-mono);
  color: var(--color-text-tertiary);
}

.shared-mark {
  font-size: 10px;
  font-family: var(--font-family-mono);
  color: var(--color-primary);
}

.mono-tip {
  font-family: var(--font-family-mono);
  font-size: var(--font-size-xs);
}

.empty-inline {
  font-size: var(--font-size-xs);
  color: var(--color-text-tertiary);
}

.footnote-inline {
  font-size: var(--font-size-xs);
  color: var(--color-text-tertiary);
}

.tree-footnotes {
  display: flex;
  flex-wrap: wrap;
  gap: 16px;
  padding-top: 8px;
  font-size: var(--font-size-xs);
  color: var(--color-text-tertiary);
}
</style>
