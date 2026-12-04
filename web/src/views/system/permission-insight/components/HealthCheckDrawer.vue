<script setup lang="ts">
import { computed, ref, shallowRef, watch } from 'vue'
import { NDrawer, NDrawerContent, NEmpty, NSpin, NTag } from 'naive-ui'
import { useI18n } from 'vue-i18n'
import { rbacInsightApi } from '@/api'
import type {
  ApiId,
  InsightMenuNode,
  InsightRoleSummary,
  InsightUserItem,
  PermissionInsightOverview,
} from '@/types/api'
import { idKey, type HealthFindingKey, type InsightFocusKind } from '../insightModel'

const props = defineProps<{
  show: boolean
  health: PermissionInsightOverview['health']
  roles: InsightRoleSummary[]
  menus: InsightMenuNode[]
  canUserMode: boolean
  canInspectRole: boolean
  canInspectMenu: boolean
}>()

const emit = defineEmits<{
  'update:show': [val: boolean]
  locate: [kind: InsightFocusKind, id: ApiId]
  filterUsers: [filter: 'overlap' | 'noRole']
}>()

const { t } = useI18n()

// 抽屉内的异常用户按独立筛选接口拉取（含后端 Enabled 与数据范围约束），不随左栏搜索或分页波动。
const loadingUsers = shallowRef(false)
const overlapUsers = ref<InsightUserItem[]>([])
const noRoleUsers = ref<InsightUserItem[]>([])
let fetchSeq = 0

watch(
  () => [props.show, props.canUserMode, props.health.overlapUsersCount, props.health.usersWithoutRoleCount] as const,
  async ([visible, canUser, overlapCount, noRoleCount]) => {
    if (!visible) return
    const reqId = ++fetchSeq
    if (!canUser) {
      overlapUsers.value = []
      noRoleUsers.value = []
      return
    }
    if (overlapCount === 0 && noRoleCount === 0) {
      overlapUsers.value = []
      noRoleUsers.value = []
      return
    }
    loadingUsers.value = true
    try {
      const [overlapRes, noRoleRes] = await Promise.all([
        overlapCount > 0 ? rbacInsightApi.users({ page: 1, pageSize: 30, filter: 'overlap' }) : Promise.resolve(null),
        noRoleCount > 0 ? rbacInsightApi.users({ page: 1, pageSize: 30, filter: 'noRole' }) : Promise.resolve(null),
      ])
      if (reqId !== fetchSeq) return
      overlapUsers.value = overlapRes?.items ?? []
      noRoleUsers.value = noRoleRes?.items ?? []
    } catch {
      if (reqId !== fetchSeq) return
      overlapUsers.value = []
      noRoleUsers.value = []
    } finally {
      if (reqId === fetchSeq) loadingUsers.value = false
    }
  },
  { immediate: true },
)

interface CheckGroup {
  key: HealthFindingKey
  title: string
  tone: 'warning' | 'error' | 'info'
  count: number
  canLocate: boolean
  userFilterAction?: 'overlap' | 'noRole'
  items: { kind: InsightFocusKind; id: ApiId; label: string; sub: string }[]
}

const groups = computed<CheckGroup[]>(() => {
  const unusedRoleSet = new Set(props.health.unusedRoleIds.map(idKey))
  const orphanMenuSet = new Set(props.health.orphanMenuIds.map(idKey))
  const missingPermSet = new Set(props.health.buttonsWithoutPermissionIds.map(idKey))
  const highSensSet = new Set(props.health.highSensitivityMenuIds.map(idKey))

  const list: CheckGroup[] = [
    {
      key: 'unusedRoles',
      title: t('permissionInsight.health.unusedRoles'),
      tone: 'warning',
      count: props.health.unusedRoleIds.length,
      canLocate: props.canInspectRole,
      items: props.roles
        .filter((r) => unusedRoleSet.has(idKey(r.id)))
        .map((r) => ({ kind: 'role', id: r.id, label: r.name, sub: r.code })),
    },
    {
      key: 'overlapUsers',
      title: t('permissionInsight.health.overlapUsers'),
      tone: 'info',
      count: props.health.overlapUsersCount,
      canLocate: props.canUserMode,
      userFilterAction: 'overlap',
      items: overlapUsers.value.map((u) => ({ kind: 'user', id: u.id, label: u.name, sub: u.account })),
    },
    {
      key: 'noRoleUsers',
      title: t('permissionInsight.health.noRoleUsers'),
      tone: 'warning',
      count: props.health.usersWithoutRoleCount,
      canLocate: props.canUserMode,
      userFilterAction: 'noRole',
      items: noRoleUsers.value.map((u) => ({ kind: 'user', id: u.id, label: u.name, sub: u.account })),
    },
    {
      key: 'orphanMenus',
      title: t('permissionInsight.health.orphanMenus'),
      tone: 'warning',
      count: props.health.orphanMenuIds.length,
      canLocate: props.canInspectMenu,
      items: props.menus
        .filter((m) => orphanMenuSet.has(idKey(m.id)))
        .slice(0, 30)
        .map((m) => ({ kind: 'menu', id: m.id, label: m.title, sub: m.permission || m.path || '' })),
    },
    {
      key: 'missingPermButtons',
      title: t('permissionInsight.health.missingPermButtons'),
      tone: 'warning',
      count: props.health.buttonsWithoutPermissionIds.length,
      canLocate: props.canInspectMenu,
      items: props.menus
        .filter((m) => missingPermSet.has(idKey(m.id)))
        .slice(0, 30)
        .map((m) => ({ kind: 'menu', id: m.id, label: m.title, sub: m.path || '' })),
    },
    {
      key: 'highSensitivity',
      title: t('permissionInsight.health.highSensitivity'),
      tone: 'error',
      count: props.health.highSensitivityMenuIds.length,
      canLocate: props.canInspectMenu,
      items: props.menus
        .filter((m) => highSensSet.has(idKey(m.id)))
        .map((m) => ({ kind: 'menu', id: m.id, label: m.title, sub: m.permission })),
    },
  ]
  return list.filter((g) => g.count > 0)
})

function onPick(canLocate: boolean, kind: InsightFocusKind, id: ApiId) {
  if (!canLocate) return
  emit('locate', kind, id)
  emit('update:show', false)
}

function onFilterUsers(filter: 'overlap' | 'noRole') {
  if (!props.canUserMode) return
  emit('filterUsers', filter)
  emit('update:show', false)
}
</script>

<template>
  <n-drawer :show="show" :width="420" placement="right" @update:show="(v) => emit('update:show', v)">
    <n-drawer-content :title="t('permissionInsight.healthDrawerTitle')" closable>
      <n-spin :show="loadingUsers">
        <n-empty v-if="groups.length === 0" :description="t('permissionInsight.health.allClear')" class="drawer-empty" />
        <div v-else class="check-groups">
          <div v-for="grp in groups" :key="grp.key" class="check-group">
            <div class="group-head">
              <span class="group-title">{{ grp.title }}</span>
              <n-tag size="tiny" :type="grp.tone" :bordered="false">{{ grp.count }}</n-tag>
            </div>

            <div class="group-items">
              <button
                v-for="item in grp.items"
                :key="`${item.kind}:${idKey(item.id)}`"
                type="button"
                class="check-item"
                :class="{ readonly: !grp.canLocate }"
                @click="onPick(grp.canLocate, item.kind, item.id)"
              >
                <span class="check-label">{{ item.label }}</span>
                <span v-if="item.sub" class="check-sub">{{ item.sub }}</span>
              </button>

              <button
                v-if="grp.userFilterAction && grp.canLocate && grp.count > grp.items.length"
                type="button"
                class="check-item action-more"
                @click="onFilterUsers(grp.userFilterAction)"
              >
                <span class="check-label">{{ t('permissionInsight.graph.viewDetail') }}</span>
              </button>
            </div>
            <div v-if="!grp.userFilterAction && grp.count > grp.items.length" class="truncated-note">
              {{ t('permissionInsight.health.truncatedListNote', { shown: grp.items.length, total: grp.count }) }}
            </div>
          </div>
        </div>
      </n-spin>
    </n-drawer-content>
  </n-drawer>
</template>

<style scoped>
.drawer-empty {
  padding: 48px 0;
}

.check-groups {
  display: flex;
  flex-direction: column;
  gap: 16px;
}

.check-group {
  display: flex;
  flex-direction: column;
  gap: 8px;
}

.group-head {
  display: flex;
  align-items: center;
  justify-content: space-between;
}

.group-title {
  font-size: var(--font-size-base);
  font-weight: var(--font-weight-semibold);
  color: var(--color-text-primary);
}

.group-items {
  display: flex;
  flex-wrap: wrap;
  gap: 6px;
}

.check-item {
  display: inline-flex;
  align-items: center;
  gap: 6px;
  max-width: 100%;
  padding: 5px 10px;
  border-radius: var(--radius-sm);
  border: 1px solid var(--color-border);
  background: var(--color-bg-elevated);
  color: var(--color-text-primary);
  font-size: var(--font-size-xs);
  cursor: pointer;
}

.check-item:not(.readonly):hover {
  border-color: var(--color-primary);
  color: var(--color-primary);
  background: var(--color-primary-light);
}

.check-item.readonly {
  cursor: default;
}

.check-item.action-more {
  border-style: dashed;
  color: var(--color-primary);
}

.check-label {
  font-weight: var(--font-weight-medium);
}

.check-sub {
  font-family: var(--font-family-mono);
  color: var(--color-text-tertiary);
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
  max-width: 160px;
}

.truncated-note {
  font-size: var(--font-size-xs);
  color: var(--color-text-tertiary);
}
</style>
