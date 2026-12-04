<script setup lang="ts">
import { computed, shallowRef } from 'vue'
import { NButton, NEmpty, NInput, NSpin, NTag } from 'naive-ui'
import { useI18n } from 'vue-i18n'
import AppIcon from '@/components/AppIcon.vue'
import {
  DataScopeType,
  type ApiId,
  type InsightMenuNode,
  type InsightModuleNode,
  type InsightRoleSummary,
  type InsightUserItem,
} from '@/types/api'
import {
  buildEnabledActionMenuSet,
  buildMenuSelectorTree,
  countEffectiveRoleMenus,
  idKey,
  type InsightFocus,
  type InsightFocusKind,
} from '../insightModel'

const props = defineProps<{
  mode: InsightFocusKind
  focus: InsightFocus | null
  users: InsightUserItem[]
  usersTotal: number
  usersLoading: boolean
  loadingMoreUsers: boolean
  userFilter: 'all' | 'noRole' | 'overlap'
  userKeyword: string
  roles: InsightRoleSummary[]
  modules: InsightModuleNode[]
  menus: InsightMenuNode[]
}>()

const emit = defineEmits<{
  'update:userFilter': [val: 'all' | 'noRole' | 'overlap']
  'update:userKeyword': [val: string]
  loadMoreUsers: []
  selectUser: [id: ApiId]
  selectRole: [id: ApiId]
  selectMenu: [id: ApiId]
}>()

const { t } = useI18n()

const roleKeyword = shallowRef('')
const menuKeyword = shallowRef('')

const filteredRoles = computed(() => {
  const kw = roleKeyword.value.trim().toLowerCase()
  if (!kw) return props.roles
  return props.roles.filter((r) => r.name.toLowerCase().includes(kw) || r.code.toLowerCase().includes(kw))
})

const enabledActionMenuIds = computed(() => buildEnabledActionMenuSet(props.menus))

const menuSelectorTree = computed(() =>
  buildMenuSelectorTree(props.modules, props.menus, menuKeyword.value, t('menu.moduleUnassigned')),
)

function scopeLabel(scopeType?: DataScopeType | null): string {
  if (scopeType === DataScopeType.All) return t('role.scope.all')
  if (scopeType === DataScopeType.Org) return t('role.scope.org')
  if (scopeType === DataScopeType.OrgAndChildren) return t('role.scope.orgAndChildren')
  if (scopeType === DataScopeType.Self) return t('role.scope.self')
  if (scopeType === DataScopeType.Custom) return t('role.scope.custom')
  return t('role.scope.unconfigured')
}

function isSelected(kind: InsightFocusKind, id: ApiId): boolean {
  return props.focus?.kind === kind && idKey(props.focus.id) === idKey(id)
}
</script>

<template>
  <aside class="target-sidebar">
    <!-- 模式 1：用户列表 -->
    <template v-if="mode === 'user'">
      <div class="sidebar-head">
        <n-input
          :value="userKeyword"
          size="small"
          clearable
          :placeholder="t('permissionInsight.sidebar.userSearch')"
          @update:value="(v) => emit('update:userKeyword', v)"
        >
          <template #prefix><AppIcon icon="ph:magnifying-glass" :size="14" /></template>
        </n-input>
        <div class="filter-row">
          <n-button
            size="tiny"
            :type="userFilter === 'all' ? 'primary' : 'default'"
            :secondary="userFilter !== 'all'"
            @click="emit('update:userFilter', 'all')"
          >
            {{ t('permissionInsight.sidebar.filterAll') }}
          </n-button>
          <n-button
            size="tiny"
            :type="userFilter === 'overlap' ? 'primary' : 'default'"
            :secondary="userFilter !== 'overlap'"
            @click="emit('update:userFilter', 'overlap')"
          >
            {{ t('permissionInsight.sidebar.filterOverlap') }}
          </n-button>
          <n-button
            size="tiny"
            :type="userFilter === 'noRole' ? 'primary' : 'default'"
            :secondary="userFilter !== 'noRole'"
            @click="emit('update:userFilter', 'noRole')"
          >
            {{ t('permissionInsight.sidebar.filterNoRole') }}
          </n-button>
        </div>
      </div>

      <div class="sidebar-body">
        <n-spin :show="usersLoading">
          <n-empty v-if="users.length === 0" :description="t('permissionInsight.sidebar.noUsers')" size="small" class="empty-pad" />
          <button
            v-for="u in users"
            :key="idKey(u.id)"
            type="button"
            class="list-item"
            :class="{ active: isSelected('user', u.id), disabled: !u.enabled }"
            @click="emit('selectUser', u.id)"
          >
            <div class="item-top">
              <span class="item-title">{{ u.name }}</span>
              <n-tag v-if="u.isSuperAdmin" size="tiny" type="warning" :bordered="false">{{ t('user.superAdmin') }}</n-tag>
              <n-tag v-else-if="!u.enabled" size="tiny" type="error" :bordered="false">{{ t('permissionInsight.graph.disabled') }}</n-tag>
              <span v-else class="item-count">{{ t('permissionInsight.sidebar.rolesCount', { count: u.activeRoleIds.length }) }}</span>
            </div>
            <div class="item-sub">
              <span>{{ u.account }}</span>
              <span v-if="u.orgName"> · {{ u.orgName }}</span>
            </div>
          </button>

          <n-button
            v-if="users.length < usersTotal"
            size="small"
            quaternary
            block
            :loading="loadingMoreUsers"
            style="margin-top: 4px"
            @click="emit('loadMoreUsers')"
          >
            {{ t('permissionInsight.sidebar.loadMore', { loaded: users.length, total: usersTotal }) }}
          </n-button>
        </n-spin>
      </div>
    </template>

    <!-- 模式 2：角色列表 -->
    <template v-else-if="mode === 'role'">
      <div class="sidebar-head">
        <n-input
          v-model:value="roleKeyword"
          size="small"
          clearable
          :placeholder="t('permissionInsight.sidebar.roleSearch')"
        >
          <template #prefix><AppIcon icon="ph:magnifying-glass" :size="14" /></template>
        </n-input>
      </div>

      <div class="sidebar-body">
        <n-empty v-if="filteredRoles.length === 0" :description="t('permissionInsight.sidebar.noRoles')" size="small" class="empty-pad" />
        <button
          v-for="r in filteredRoles"
          :key="idKey(r.id)"
          type="button"
          class="list-item"
          :class="{ active: isSelected('role', r.id), disabled: !r.enabled }"
          @click="emit('selectRole', r.id)"
        >
          <div class="item-top">
            <span class="item-title">{{ r.name }}</span>
            <n-tag v-if="!r.enabled" size="tiny" type="error" :bordered="false">{{ t('permissionInsight.graph.disabled') }}</n-tag>
            <span v-else class="item-count">{{ t('permissionInsight.sidebar.holdersCount', { count: r.activeHolderCount }) }}</span>
          </div>
          <div class="item-sub">
            <span>{{ scopeLabel(r.scopeType) }}</span>
            <span> · {{ t('permissionInsight.sidebar.permsCount', { count: countEffectiveRoleMenus(r.menuIds, enabledActionMenuIds) }) }}</span>
          </div>
        </button>
      </div>
    </template>

    <!-- 模式 3：菜单与按钮树 -->
    <template v-else>
      <div class="sidebar-head">
        <n-input
          v-model:value="menuKeyword"
          size="small"
          clearable
          :placeholder="t('permissionInsight.sidebar.menuSearch')"
        >
          <template #prefix><AppIcon icon="ph:magnifying-glass" :size="14" /></template>
        </n-input>
      </div>

      <div class="sidebar-body">
        <n-empty v-if="menuSelectorTree.length === 0" :description="t('permissionInsight.sidebar.noMenus')" size="small" class="empty-pad" />
        <div v-for="mod in menuSelectorTree" :key="mod.moduleKey" class="menu-mod-group">
          <div class="menu-mod-title">{{ mod.moduleTitle }}</div>

          <button
            v-for="btn in mod.directButtons"
            :key="idKey(btn.id)"
            type="button"
            class="menu-node-btn"
            :class="{ active: isSelected('menu', btn.id), disabled: !btn.enabled }"
            @click="emit('selectMenu', btn.id)"
          >
            <span class="menu-node-name">{{ btn.title }}</span>
            <span class="menu-node-meta">{{ btn.grantingRoleCount }}</span>
          </button>

          <div v-for="page in mod.pages" :key="idKey(page.menu.id)" class="menu-page-block">
            <button
              type="button"
              class="menu-node-page"
              :class="{ active: isSelected('menu', page.menu.id), disabled: !page.menu.enabled }"
              @click="emit('selectMenu', page.menu.id)"
            >
              <AppIcon v-if="page.menu.icon" :icon="page.menu.icon" :size="14" />
              <span class="menu-node-name">{{ page.menu.title }}</span>
              <span class="menu-node-meta">{{ page.menu.grantingRoleCount }}</span>
            </button>

            <div v-if="page.buttons.length > 0" class="menu-btn-children">
              <button
                v-for="btn in page.buttons"
                :key="idKey(btn.id)"
                type="button"
                class="menu-node-btn"
                :class="{ active: isSelected('menu', btn.id), disabled: !btn.enabled }"
                @click="emit('selectMenu', btn.id)"
              >
                <span class="menu-node-name">{{ btn.title }}</span>
                <span v-if="btn.isHighSensitivity" class="sens-dot" />
                <span class="menu-node-meta">{{ btn.grantingRoleCount }}</span>
              </button>
            </div>
          </div>
        </div>
      </div>
    </template>
  </aside>
</template>

<style scoped>
.target-sidebar {
  display: flex;
  flex-direction: column;
  background: var(--color-bg-container);
  border: 1px solid var(--color-border);
  border-radius: var(--radius-lg);
  overflow: hidden;
  min-height: 0;
}

.sidebar-head {
  display: flex;
  flex-direction: column;
  gap: 8px;
  padding: 12px;
  border-bottom: 1px solid var(--color-border);
}

.filter-row {
  display: flex;
  gap: 6px;
}

.sidebar-body {
  flex: 1;
  overflow-y: auto;
  padding: 8px;
  display: flex;
  flex-direction: column;
  gap: 4px;
}

.empty-pad {
  padding: 40px 0;
}

.list-item {
  width: 100%;
  display: flex;
  flex-direction: column;
  gap: 3px;
  padding: 9px 10px;
  border-radius: var(--radius-md);
  border: 1px solid transparent;
  background: transparent;
  text-align: left;
  cursor: pointer;
  transition: background-color var(--motion-duration-feedback) var(--motion-ease-standard),
    border-color var(--motion-duration-feedback) var(--motion-ease-standard);
}

.list-item:hover {
  background: var(--color-fill);
}

.list-item.active {
  background: var(--color-primary-light);
  border-color: var(--color-primary);
}

.list-item.disabled {
  opacity: 0.65;
}

.item-top {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 8px;
}

.item-title {
  font-size: var(--font-size-base);
  font-weight: var(--font-weight-medium);
  color: var(--color-text-primary);
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}

.item-count {
  font-size: var(--font-size-xs);
  color: var(--color-text-tertiary);
  flex-shrink: 0;
}

.item-sub {
  font-size: var(--font-size-xs);
  color: var(--color-text-tertiary);
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}

.menu-mod-group {
  display: flex;
  flex-direction: column;
  gap: 2px;
  margin-bottom: 8px;
}

.menu-mod-title {
  padding: 4px 8px;
  font-size: var(--font-size-xs);
  font-weight: var(--font-weight-semibold);
  color: var(--color-text-tertiary);
}

.menu-page-block {
  display: flex;
  flex-direction: column;
  gap: 2px;
}

.menu-node-page,
.menu-node-btn {
  width: 100%;
  display: flex;
  align-items: center;
  gap: 6px;
  padding: 6px 8px;
  border-radius: var(--radius-sm);
  border: 1px solid transparent;
  background: transparent;
  color: var(--color-text-primary);
  font-size: var(--font-size-sm);
  text-align: left;
  cursor: pointer;
}

.menu-node-page:hover,
.menu-node-btn:hover {
  background: var(--color-fill);
}

.menu-node-page.active,
.menu-node-btn.active {
  background: var(--color-primary-light);
  border-color: var(--color-primary);
  color: var(--color-primary);
}

.menu-node-page.disabled,
.menu-node-btn.disabled {
  opacity: 0.55;
}

.menu-btn-children {
  margin-left: 14px;
  padding-left: 8px;
  border-left: 1px solid var(--color-border);
  display: flex;
  flex-direction: column;
  gap: 1px;
}

.menu-node-btn {
  font-size: var(--font-size-xs);
  color: var(--color-text-secondary);
  padding: 4px 8px;
}

.menu-node-name {
  flex: 1;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}

.menu-node-meta {
  font-size: var(--font-size-xs);
  font-family: var(--font-family-mono);
  color: var(--color-text-tertiary);
}

.sens-dot {
  width: 6px;
  height: 6px;
  border-radius: 50%;
  background: var(--color-danger);
  flex-shrink: 0;
}
</style>
