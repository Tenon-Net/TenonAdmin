<script setup lang="ts">
import { computed, onActivated, onBeforeUnmount, onDeactivated, onMounted, ref, shallowRef, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { NAutoComplete, NBadge, NButton, NEmpty, NSpin, NTab, NTabs, NTag, useMessage } from 'naive-ui'
import { useI18n } from 'vue-i18n'
import AppIcon from '@/components/AppIcon.vue'
import { rbacInsightApi } from '@/api'
import { useAuthStore } from '@/stores/auth'
import { translateError } from '@/utils/error'
import {
  DataScopeType,
  type InsightUserItem,
  type MenuPermissionTrace,
  type PermissionInsightOverview,
  type RolePermissionTrace,
  type UserPermissionTrace,
} from '@/types/api'
import {
  buildEnabledActionMenuSet,
  buildQuickSearchOptions,
  countEffectiveRoleMenus,
  countHealthIssues,
  formatFocusQuery,
  idKey,
  parseFocusQuery,
  parseHealthFindingQuery,
  type InsightFocus,
  type InsightFocusKind,
} from './insightModel'
import TargetSidebar from './components/TargetSidebar.vue'
import RelationTree from './components/RelationTree.vue'
import PermissionDetailList from './components/PermissionDetailList.vue'
import HealthCheckDrawer from './components/HealthCheckDrawer.vue'

const PAGE_SIZE = 60

const { t } = useI18n()
const message = useMessage()
const route = useRoute()
const router = useRouter()
const auth = useAuthStore()

// ── 细粒度按钮权限门控（避免部分授权管理员挂载或跳转时触发 403）──
const canOverview = computed(() => auth.hasPerm('GET:/api/v1/sys/rbac/insight/overview'))
const canUsers = computed(() => auth.hasPerm('GET:/api/v1/sys/rbac/insight/users'))
const canInspectUser = computed(() => auth.hasPerm('GET:/api/v1/sys/rbac/insight/user/{id}'))
const canInspectRole = computed(() => auth.hasPerm('GET:/api/v1/sys/rbac/insight/role/{id}'))
const canInspectMenu = computed(() => auth.hasPerm('GET:/api/v1/sys/rbac/insight/menu/{id}'))

const canUserMode = computed(() => canUsers.value && canInspectUser.value)
const canRoleMode = computed(() => canOverview.value && canInspectRole.value)
const canMenuMode = computed(() => canOverview.value && canInspectMenu.value)
const hasAnyMode = computed(() => canUserMode.value || canRoleMode.value || canMenuMode.value)

function canInspectKind(kind: InsightFocusKind): boolean {
  if (kind === 'user') return canInspectUser.value
  if (kind === 'role') return canInspectRole.value
  return canInspectMenu.value
}

// ── 全局概览与用户列表分页 ──
const overviewLoading = shallowRef(false)
const overview = ref<PermissionInsightOverview>({
  modules: [],
  menus: [],
  orgs: [],
  roles: [],
  health: {
    unusedRoleIds: [],
    orphanMenuIds: [],
    buttonsWithoutPermissionIds: [],
    usersWithoutRoleCount: 0,
    overlapUsersCount: 0,
    highSensitivityMenuIds: [],
    superAdminCount: 0,
  },
})

const usersLoading = shallowRef(false)
const loadingMoreUsers = shallowRef(false)
const users = ref<InsightUserItem[]>([])
const usersTotal = shallowRef(0)
const userPage = shallowRef(1)
const userFilter = shallowRef<'all' | 'noRole' | 'overlap'>('all')
const userKeyword = shallowRef('')

// ── 顶部模式、搜索、视角与异常抽屉 ──
const mode = shallowRef<InsightFocusKind>('user')
const rightView = shallowRef<'graph' | 'detail' | 'dataScope'>('graph')
const detailModuleFilter = shallowRef<string>('__all__')
const quickQuery = shallowRef('')
const quickRemoteUsers = ref<InsightUserItem[]>([])
const healthDrawerOpen = shallowRef(false)

// ── 当前焦点、历史栈与追溯载荷 ──
const focus = shallowRef<InsightFocus | null>(null)
const history = ref<InsightFocus[]>([])
const traceLoading = shallowRef(false)
const userTrace = ref<UserPermissionTrace | null>(null)
const roleTrace = ref<RolePermissionTrace | null>(null)
const menuTrace = ref<MenuPermissionTrace | null>(null)

async function loadOverview() {
  if (!canOverview.value) return
  overviewLoading.value = true
  try {
    overview.value = await rbacInsightApi.overview()
  } catch (e) {
    message.error(translateError(e))
  } finally {
    overviewLoading.value = false
  }
}

let userSearchTimer: ReturnType<typeof setTimeout> | null = null
async function loadUsers(page = 1, append = false) {
  if (!canUsers.value) return
  if (append) loadingMoreUsers.value = true
  else usersLoading.value = true
  try {
    const res = await rbacInsightApi.users({
      page,
      pageSize: PAGE_SIZE,
      keyword: userKeyword.value.trim() || undefined,
      filter: userFilter.value,
    })
    userPage.value = page
    usersTotal.value = res.total
    users.value = append ? [...users.value, ...res.items] : res.items
  } catch (e) {
    message.error(translateError(e))
  } finally {
    usersLoading.value = false
    loadingMoreUsers.value = false
  }
}

function loadMoreUsers() {
  if (loadingMoreUsers.value || users.value.length >= usersTotal.value) return
  void loadUsers(userPage.value + 1, true)
}

watch(userFilter, () => void loadUsers(1, false))
watch(userKeyword, () => {
  if (userSearchTimer) clearTimeout(userSearchTimer)
  userSearchTimer = setTimeout(() => void loadUsers(1, false), 180)
})

let quickUserTimer: ReturnType<typeof setTimeout> | null = null
watch(quickQuery, (q) => {
  if (quickUserTimer) clearTimeout(quickUserTimer)
  const kw = q.trim()
  if (!kw || !canUserMode.value) {
    quickRemoteUsers.value = []
    return
  }
  quickUserTimer = setTimeout(async () => {
    try {
      const res = await rbacInsightApi.users({ page: 1, pageSize: 10, keyword: kw })
      quickRemoteUsers.value = res.items
    } catch {
      // 快查联想失败静默降级为已加载列表，不打断输入体验。
    }
  }, 180)
})

let traceSeq = 0
async function loadTrace(target: InsightFocus) {
  if (!canInspectKind(target.kind)) return
  const reqId = ++traceSeq
  traceLoading.value = true
  userTrace.value = null
  roleTrace.value = null
  menuTrace.value = null
  try {
    if (target.kind === 'user') {
      const data = await rbacInsightApi.user(target.id)
      if (reqId === traceSeq) userTrace.value = data
    } else if (target.kind === 'role') {
      const data = await rbacInsightApi.role(target.id)
      if (reqId === traceSeq) roleTrace.value = data
    } else {
      const data = await rbacInsightApi.menu(target.id)
      if (reqId === traceSeq) menuTrace.value = data
    }
  } catch (e) {
    message.error(translateError(e))
  } finally {
    if (reqId === traceSeq) traceLoading.value = false
  }
}

function syncUrlFocus(next: InsightFocus) {
  if (route.path !== '/system/permission-insight') return
  const { finding: _finding, q: _q, ...rest } = route.query
  void router.replace({ query: { ...rest, focus: formatFocusQuery(next) } })
}

function applyFocus(next: InsightFocus, pushHistory = true) {
  if (!canInspectKind(next.kind)) return
  if (pushHistory && focus.value && (focus.value.kind !== next.kind || idKey(focus.value.id) !== idKey(next.id))) {
    history.value = [...history.value.slice(-9), focus.value]
  }
  focus.value = next
  mode.value = next.kind
  if (next.kind === 'menu') {
    rightView.value = 'graph'
  }
  syncUrlFocus(next)
  void loadTrace(next)
}

function pickInitialDefaultFocus() {
  if (canUserMode.value && users.value[0]) {
    applyFocus({ kind: 'user', id: users.value[0].id }, false)
  } else if (canRoleMode.value && overview.value.roles[0]) {
    applyFocus({ kind: 'role', id: overview.value.roles[0].id }, false)
  } else if (canMenuMode.value) {
    const firstMenu = overview.value.menus.find((m) => m.type === 2 || m.type === 3)
    if (firstMenu) applyFocus({ kind: 'menu', id: firstMenu.id }, false)
  }
}

function switchMode(nextMode: InsightFocusKind) {
  mode.value = nextMode
  if (focus.value?.kind === nextMode) return
  if (nextMode === 'user' && canInspectUser.value && users.value[0]) {
    applyFocus({ kind: 'user', id: users.value[0].id })
  } else if (nextMode === 'role' && canInspectRole.value && overview.value.roles[0]) {
    applyFocus({ kind: 'role', id: overview.value.roles[0].id })
  } else if (nextMode === 'menu' && canInspectMenu.value) {
    const firstMenu = overview.value.menus.find((m) => m.type === 2 || m.type === 3)
    if (firstMenu) applyFocus({ kind: 'menu', id: firstMenu.id })
  }
}

function goBack() {
  const prev = history.value[history.value.length - 1]
  if (!prev) return
  history.value = history.value.slice(0, -1)
  applyFocus(prev, false)
}

// KeepAlive 生命周期隔离：仅在当前页签激活且无弹窗/下拉层聚焦时响应 Esc 回退。
const pageActive = shallowRef(true)
let keyListenerBound = false

function bindEscListener() {
  if (keyListenerBound) return
  window.addEventListener('keydown', onEscKey)
  keyListenerBound = true
}

function unbindEscListener() {
  if (!keyListenerBound) return
  window.removeEventListener('keydown', onEscKey)
  keyListenerBound = false
}

function onEscKey(e: KeyboardEvent) {
  if (e.key !== 'Escape' || e.defaultPrevented) return
  if (!pageActive.value || route.path !== '/system/permission-insight') return
  if (healthDrawerOpen.value || history.value.length === 0) return
  const activeTag = (document.activeElement as HTMLElement | null)?.tagName
  if (activeTag === 'INPUT' || activeTag === 'TEXTAREA') return
  if (document.querySelector('.n-modal-mask, .n-base-select-menu')) return
  goBack()
}

onActivated(() => {
  pageActive.value = true
  bindEscListener()
})

onDeactivated(() => {
  pageActive.value = false
  unbindEscListener()
})

const mergedQuickUsers = computed(() => {
  const seen = new Set<string>()
  const out: InsightUserItem[] = []
  for (const u of [...quickRemoteUsers.value, ...users.value]) {
    const k = idKey(u.id)
    if (!seen.has(k)) {
      seen.add(k)
      out.push(u)
    }
  }
  return out
})

const quickOptions = computed(() =>
  buildQuickSearchOptions({
    keyword: quickQuery.value,
    users: mergedQuickUsers.value,
    roles: overview.value.roles,
    menus: overview.value.menus,
    canUser: canInspectUser.value,
    canRole: canInspectRole.value,
    canMenu: canInspectMenu.value,
  }),
)

function onQuickSelect(val: string) {
  const parsed = parseFocusQuery(val)
  if (parsed) {
    applyFocus(parsed)
    quickQuery.value = ''
  }
}

function clearOneShotQueryParams() {
  if (route.path !== '/system/permission-insight') return
  if (route.query.finding === undefined && route.query.q === undefined) return
  const { finding: _finding, q: _q, ...rest } = route.query
  void router.replace({ query: rest })
}

onMounted(async () => {
  bindEscListener()
  if (canRoleMode.value && !canUserMode.value) mode.value = 'role'
  else if (canMenuMode.value && !canUserMode.value) mode.value = 'menu'

  await Promise.all([loadOverview(), loadUsers(1, false)])

  const initialFocus = parseFocusQuery(route.query.focus)
  const initialFinding = parseHealthFindingQuery(route.query.finding)
  const initialQ = typeof route.query.q === 'string' ? route.query.q.trim() : ''

  if (initialFinding && canOverview.value) {
    healthDrawerOpen.value = true
    clearOneShotQueryParams()
  }

  if (initialFocus && canInspectKind(initialFocus.kind)) {
    applyFocus(initialFocus, false)
  } else if (initialQ) {
    quickQuery.value = initialQ
    const topHit = buildQuickSearchOptions({
      keyword: initialQ,
      users: users.value,
      roles: overview.value.roles,
      menus: overview.value.menus,
      canUser: canInspectUser.value,
      canRole: canInspectRole.value,
      canMenu: canInspectMenu.value,
    })[0]
    if (topHit) onQuickSelect(topHit.value)
    else {
      clearOneShotQueryParams()
      pickInitialDefaultFocus()
    }
  } else {
    pickInitialDefaultFocus()
  }
})

onBeforeUnmount(() => {
  unbindEscListener()
  if (userSearchTimer) clearTimeout(userSearchTimer)
  if (quickUserTimer) clearTimeout(quickUserTimer)
})

watch(
  () => [route.path, route.query.focus, route.query.finding, route.query.q] as const,
  ([path, rawFocus, rawFinding, rawQ]) => {
    if (path !== '/system/permission-insight' || !pageActive.value) return
    const parsedFocus = parseFocusQuery(rawFocus)
    if (
      parsedFocus &&
      canInspectKind(parsedFocus.kind) &&
      (!focus.value || focus.value.kind !== parsedFocus.kind || idKey(focus.value.id) !== idKey(parsedFocus.id))
    ) {
      applyFocus(parsedFocus, false)
    }
    if (parseHealthFindingQuery(rawFinding) && canOverview.value) {
      healthDrawerOpen.value = true
      clearOneShotQueryParams()
    }
    if (typeof rawQ === 'string' && rawQ.trim()) {
      const kw = rawQ.trim()
      quickQuery.value = kw
      const topHit = buildQuickSearchOptions({
        keyword: kw,
        users: mergedQuickUsers.value,
        roles: overview.value.roles,
        menus: overview.value.menus,
        canUser: canInspectUser.value,
        canRole: canInspectRole.value,
        canMenu: canInspectMenu.value,
      })[0]
      if (!parsedFocus && topHit) onQuickSelect(topHit.value)
      else clearOneShotQueryParams()
    }
  },
)

const healthIssueCount = computed(() => countHealthIssues(overview.value.health))
const enabledActionMenuIds = computed(() => buildEnabledActionMenuSet(overview.value.menus))

function scopeLabel(scopeType?: DataScopeType | null): string {
  if (scopeType === DataScopeType.All) return t('role.scope.all')
  if (scopeType === DataScopeType.Org) return t('role.scope.org')
  if (scopeType === DataScopeType.OrgAndChildren) return t('role.scope.orgAndChildren')
  if (scopeType === DataScopeType.Self) return t('role.scope.self')
  if (scopeType === DataScopeType.Custom) return t('role.scope.custom')
  return t('role.scope.unconfigured')
}

function openDetailForModule(moduleKey: string) {
  detailModuleFilter.value = moduleKey
  rightView.value = 'detail'
}

function onDrawerFilterUsers(filter: 'overlap' | 'noRole') {
  if (!canUserMode.value) return
  mode.value = 'user'
  userKeyword.value = ''
  userFilter.value = filter
}
</script>

<template>
  <div class="insight-page">
    <n-empty v-if="!hasAnyMode" :description="t('permissionInsight.noPermHint')" style="padding: 80px 0" />

    <template v-else>
      <!-- 顶部一行工具栏 -->
      <header class="top-toolbar">
        <div class="mode-switch" role="group">
          <n-button
            v-if="canUserMode"
            size="small"
            :type="mode === 'user' ? 'primary' : 'default'"
            :secondary="mode !== 'user'"
            @click="switchMode('user')"
          >
            {{ t('permissionInsight.modes.user') }}
          </n-button>
          <n-button
            v-if="canRoleMode"
            size="small"
            :type="mode === 'role' ? 'primary' : 'default'"
            :secondary="mode !== 'role'"
            @click="switchMode('role')"
          >
            {{ t('permissionInsight.modes.role') }}
          </n-button>
          <n-button
            v-if="canMenuMode"
            size="small"
            :type="mode === 'menu' ? 'primary' : 'default'"
            :secondary="mode !== 'menu'"
            @click="switchMode('menu')"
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
            @select="onQuickSelect"
          >
            <template #prefix><AppIcon icon="ph:magnifying-glass" :size="14" /></template>
          </n-auto-complete>
        </div>

        <div class="toolbar-actions">
          <n-button v-if="history.length > 0" size="small" secondary @click="goBack">
            <template #icon><AppIcon icon="ph:arrows-left-right-duotone" :size="14" /></template>
            {{ t('permissionInsight.back') }}
          </n-button>
          <n-badge v-if="canOverview" :value="healthIssueCount" :max="99" :show="healthIssueCount > 0">
            <n-button size="small" secondary :loading="overviewLoading" @click="healthDrawerOpen = true">
              <template #icon><AppIcon icon="ph:warning-octagon-duotone" :size="14" /></template>
              {{ t('permissionInsight.healthCheck') }}
            </n-button>
          </n-badge>
        </div>
      </header>

      <!-- 左右两栏主体 -->
      <div class="main-split">
        <TargetSidebar
          :mode="mode"
          :focus="focus"
          :users="users"
          :users-total="usersTotal"
          :users-loading="usersLoading"
          :loading-more-users="loadingMoreUsers"
          :user-filter="userFilter"
          :user-keyword="userKeyword"
          :roles="overview.roles"
          :modules="overview.modules"
          :menus="overview.menus"
          @update:user-filter="(v) => (userFilter = v)"
          @update:user-keyword="(v) => (userKeyword = v)"
          @load-more-users="loadMoreUsers"
          @select-user="(id) => applyFocus({ kind: 'user', id })"
          @select-role="(id) => applyFocus({ kind: 'role', id })"
          @select-menu="(id) => applyFocus({ kind: 'menu', id })"
        />

        <section class="detail-pane">
          <div v-if="focus" class="pane-head">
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
                  {{ t('permissionInsight.sidebar.permsCount', { count: countEffectiveRoleMenus(roleTrace.role.menuIds, enabledActionMenuIds) }) }}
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

          <div class="pane-body">
            <n-spin :show="traceLoading">
              <RelationTree
                v-if="rightView === 'graph' || focus?.kind === 'menu' || !canOverview"
                :focus="focus"
                :can-inspect-user="canInspectUser"
                :can-inspect-role="canInspectRole"
                :can-inspect-menu="canInspectMenu"
                :overview-modules="overview.modules"
                :overview-menus="overview.menus"
                :user-trace="userTrace"
                :role-trace="roleTrace"
                :menu-trace="menuTrace"
                @select-user="(id) => applyFocus({ kind: 'user', id })"
                @select-role="(id) => applyFocus({ kind: 'role', id })"
                @select-menu="(id) => applyFocus({ kind: 'menu', id })"
                @open-detail-module="openDetailForModule"
              />
              <PermissionDetailList
                v-else
                :tab="rightView"
                :focus="focus"
                :initial-module-filter="detailModuleFilter"
                :can-inspect-menu="canInspectMenu"
                :overview-modules="overview.modules"
                :overview-menus="overview.menus"
                :overview-orgs="overview.orgs"
                :overview-roles="overview.roles"
                :user-trace="userTrace"
                :role-trace="roleTrace"
                @select-menu="(id) => applyFocus({ kind: 'menu', id })"
              />
            </n-spin>
          </div>
        </section>
      </div>

      <HealthCheckDrawer
        v-if="canOverview"
        v-model:show="healthDrawerOpen"
        :health="overview.health"
        :roles="overview.roles"
        :menus="overview.menus"
        :can-user-mode="canUserMode"
        :can-inspect-role="canInspectRole"
        :can-inspect-menu="canInspectMenu"
        @locate="(kind, id) => applyFocus({ kind, id })"
        @filter-users="onDrawerFilterUsers"
      />
    </template>
  </div>
</template>

<style scoped>
.insight-page {
  display: flex;
  flex-direction: column;
  gap: 12px;
  height: calc(100vh - 140px);
  min-height: 560px;
}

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

.main-split {
  flex: 1;
  min-height: 0;
  display: grid;
  grid-template-columns: 272px minmax(0, 1fr);
  gap: 12px;
}

.detail-pane {
  display: flex;
  flex-direction: column;
  background: var(--color-bg-container);
  border: 1px solid var(--color-border);
  border-radius: var(--radius-lg);
  overflow: hidden;
  min-width: 0;
  min-height: 0;
}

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

.pane-body {
  flex: 1;
  min-height: 0;
  overflow-y: auto;
  padding: 16px;
}

@media (max-width: 960px) {
  .insight-page {
    height: auto;
  }
  .main-split {
    grid-template-columns: 1fr;
  }
}
</style>
