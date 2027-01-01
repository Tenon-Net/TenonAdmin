<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref, shallowRef, watch } from 'vue'
import { useRouter } from 'vue-router'
import { NAlert, NButton, NCheckbox, NEmpty, NInput, NSelect, NSpin, NSwitch, NTag, useMessage } from 'naive-ui'
import { useI18n } from 'vue-i18n'
import AppIcon from '@/components/AppIcon.vue'
import { rbacInsightApi, roleApi } from '@/api'
import { useAuthStore } from '@/stores/auth'
import { translateError } from '@/utils/error'
import { DataScopeType, type ApiId, type PermissionInsightOverview } from '@/types/api'
import { MenuType } from '@/types/menu'
import {
  buildMatrixRelationIndex,
  buildMatrixRows,
  buildModuleOptions,
  collectExpandableMatrixKeys,
  computeMatrixChanges,
  filterVisibleRoles,
  resolveDefaultSelectedRoleKeys,
  toggleMatrixCell,
} from '../matrixModel'

const emit = defineEmits<{
  dirtyChange: [dirty: boolean]
}>()

const { t } = useI18n()
const message = useMessage()
const router = useRouter()
const auth = useAuthStore()

const loading = shallowRef(false)
const saving = shallowRef(false)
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

const selectedRoleKeys = ref<string[]>([])
const moduleFilter = shallowRef<string>('__all__')
const keyword = shallowRef('')
const onlyDiff = shallowRef(false)
const collapsedKeys = ref<Set<string>>(new Set())
const hoverRowKey = shallowRef<string | null>(null)
const hoverRoleKey = shallowRef<string | null>(null)

const initialByRole = ref<Map<string, Set<string>>>(new Map())
const draftByRole = ref<Map<string, Set<string>>>(new Map())

const canEdit = computed(
  () => auth.isSuperAdmin && auth.hasPerm('PUT:/api/v1/sys/role/menus/batch'),
)
const canInspectRole = computed(
  () =>
    auth.hasPerm('GET:/api/v1/sys/rbac/insight/overview') &&
    auth.hasPerm('GET:/api/v1/sys/rbac/insight/role/{id}'),
)

function cloneMap(src: Map<string, Set<string>>): Map<string, Set<string>> {
  const next = new Map<string, Set<string>>()
  for (const [k, v] of src.entries()) next.set(k, new Set(v))
  return next
}

async function load() {
  loading.value = true
  try {
    const data = await rbacInsightApi.overview()
    overview.value = data
    const base = new Map<string, Set<string>>()
    for (const r of data.roles) {
      base.set(String(r.id), new Set(r.menuIds.map(String)))
    }
    initialByRole.value = base
    draftByRole.value = cloneMap(base)

    // 保留用户已挑选的有效列；首次加载按默认规则挑选（<=8 全选，>8 取前 6 个启用角色）。
    const validIds = new Set(data.roles.map((r) => String(r.id)))
    const kept = selectedRoleKeys.value.filter((k) => validIds.has(k))
    selectedRoleKeys.value = kept.length > 0 ? kept : resolveDefaultSelectedRoleKeys(data.roles)
  } catch (e) {
    message.error(translateError(e))
  } finally {
    loading.value = false
  }
}

onMounted(() => void load())

const rolePickerOptions = computed(() =>
  overview.value.roles.map((r) => ({
    label: `${r.name} (${r.code})`,
    value: String(r.id),
  })),
)

const visibleRoles = computed(() => filterVisibleRoles(overview.value.roles, selectedRoleKeys.value))

const defaultRoleKeys = computed(() => resolveDefaultSelectedRoleKeys(overview.value.roles))

const isRoleSelectionCustomized = computed(() => {
  if (selectedRoleKeys.value.length !== defaultRoleKeys.value.length) return true
  return selectedRoleKeys.value.some((k, idx) => k !== defaultRoleKeys.value[idx])
})

function resetRoleSelection() {
  selectedRoleKeys.value = [...defaultRoleKeys.value]
}

function removeRoleColumn(roleKey: string) {
  if (selectedRoleKeys.value.length <= 1) return
  selectedRoleKeys.value = selectedRoleKeys.value.filter((k) => k !== roleKey)
}

const moduleOptions = computed(() =>
  buildModuleOptions(overview.value.modules, t('role.matrixModuleAll'), t('menu.moduleUnassigned')),
)

const relationIndex = computed(() => buildMatrixRelationIndex(overview.value.menus))

const rows = computed(() =>
  buildMatrixRows({
    menus: overview.value.menus,
    roles: visibleRoles.value,
    draftByRole: draftByRole.value,
    moduleFilter: moduleFilter.value,
    keyword: keyword.value,
    onlyDiff: onlyDiff.value && visibleRoles.value.length >= 2,
    collapsedKeys: collapsedKeys.value,
  }),
)

const changes = computed(() =>
  computeMatrixChanges(overview.value.roles, overview.value.menus, initialByRole.value, draftByRole.value),
)

const isDirty = computed(() => changes.value.items.length > 0)
watch(isDirty, (val) => emit('dirtyChange', val), { immediate: true })
onBeforeUnmount(() => emit('dirtyChange', false))

const dirtyRoleKeys = computed(() => new Set(changes.value.items.map((item) => String(item.roleId))))

const allExpandableKeys = computed(() =>
  collectExpandableMatrixKeys({
    menus: overview.value.menus,
    roles: visibleRoles.value,
    draftByRole: draftByRole.value,
    moduleFilter: moduleFilter.value,
    keyword: keyword.value,
    onlyDiff: onlyDiff.value && visibleRoles.value.length >= 2,
  }),
)

const allCollapsed = computed(
  () => allExpandableKeys.value.size > 0 && !rows.value.some((r) => r.expandable && !collapsedKeys.value.has(r.key)),
)

function toggleExpandAll() {
  if (allCollapsed.value) {
    collapsedKeys.value = new Set()
  } else {
    collapsedKeys.value = new Set(allExpandableKeys.value)
  }
}

function toggleRowCollapse(key: string) {
  const next = new Set(collapsedKeys.value)
  if (next.has(key)) next.delete(key)
  else next.add(key)
  collapsedKeys.value = next
}

function isChecked(roleId: ApiId, menuKey: string): boolean {
  return draftByRole.value.get(String(roleId))?.has(menuKey) ?? false
}

function isCellDirty(roleId: ApiId, menuKey: string): boolean {
  const rk = String(roleId)
  const initVal = initialByRole.value.get(rk)?.has(menuKey) ?? false
  const draftVal = draftByRole.value.get(rk)?.has(menuKey) ?? false
  return initVal !== draftVal
}

function onToggleCell(roleId: ApiId, menuKey: string, checked: boolean) {
  if (!canEdit.value) return
  const rk = String(roleId)
  const cur = draftByRole.value.get(rk) ?? new Set<string>()
  const nextSet = toggleMatrixCell(cur, menuKey, checked, relationIndex.value)
  const nextMap = new Map(draftByRole.value)
  nextMap.set(rk, nextSet)
  draftByRole.value = nextMap
}

function discardChanges() {
  draftByRole.value = cloneMap(initialByRole.value)
}

async function saveChanges() {
  if (!canEdit.value || changes.value.items.length === 0) return
  saving.value = true
  try {
    const roleCount = changes.value.items.length
    await roleApi.setMenusBatch(changes.value.items)
    message.success(t('role.matrixSaved', { roles: roleCount }))
    await load()
  } catch (e) {
    message.error(translateError(e))
  } finally {
    saving.value = false
  }
}

function scopeText(scopeType?: DataScopeType | null): string {
  if (scopeType === DataScopeType.All) return t('role.scope.all')
  if (scopeType === DataScopeType.Org) return t('role.scope.org')
  if (scopeType === DataScopeType.OrgAndChildren) return t('role.scope.orgAndChildren')
  if (scopeType === DataScopeType.Self) return t('role.scope.self')
  if (scopeType === DataScopeType.Custom) return t('role.scope.custom')
  return t('role.scope.unconfigured')
}

function jumpRoleInsight(roleId: ApiId) {
  void router.push({ path: '/system/permission-insight', query: { focus: `role:${String(roleId)}` } })
}
</script>

<template>
  <div class="matrix-wrap">
    <div class="matrix-toolbar">
      <n-select
        v-model:value="selectedRoleKeys"
        multiple
        filterable
        clearable
        max-tag-count="responsive"
        size="small"
        :options="rolePickerOptions"
        :placeholder="t('role.matrixRolePickerPlaceholder')"
        class="role-picker"
      />
      <span v-if="overview.roles.length > 0" class="role-count-hint">
        {{ t('role.matrixSelectedCount', { selected: visibleRoles.length, total: overview.roles.length }) }}
      </span>
      <n-button v-if="isRoleSelectionCustomized" size="tiny" quaternary @click="resetRoleSelection">
        {{ t('role.matrixResetRoles') }}
      </n-button>

      <span class="toolbar-sep" />

      <n-select
        v-model:value="moduleFilter"
        :options="moduleOptions"
        size="small"
        style="width: 150px"
      />
      <n-input
        v-model:value="keyword"
        size="small"
        clearable
        :placeholder="t('role.matrixSearchPlaceholder')"
        style="width: 220px"
      >
        <template #prefix><AppIcon icon="ph:magnifying-glass" :size="14" /></template>
      </n-input>
      <label class="diff-switch" :class="{ disabled: visibleRoles.length < 2 }">
        <n-switch v-model:value="onlyDiff" size="small" :disabled="visibleRoles.length < 2" />
        <span>{{ t('role.matrixOnlyDiff') }}</span>
      </label>
      <n-button size="small" quaternary :disabled="allExpandableKeys.size === 0" @click="toggleExpandAll">
        {{ allCollapsed ? t('role.matrixExpandAll') : t('role.matrixCollapseAll') }}
      </n-button>
    </div>

    <n-alert v-if="!canEdit" type="info" :bordered="false" style="margin-bottom: 6px">
      {{ t('role.matrixReadonlyHint') }}
    </n-alert>

    <n-spin :show="loading">
      <n-empty
        v-if="visibleRoles.length === 0"
        :description="t('role.matrixPickRolesEmpty')"
        style="padding: 48px 0"
      />
      <n-empty
        v-else-if="rows.length === 0"
        :description="t('role.matrixNoMatch')"
        style="padding: 48px 0"
      />
      <div v-else class="matrix-scroll">
        <table class="matrix-table">
          <thead>
            <tr>
              <th class="sticky-col head-corner">{{ t('role.matrixMenuCol') }}</th>
              <th
                v-for="r in visibleRoles"
                :key="String(r.id)"
                class="role-col-head"
                :class="{ 'col-hover': hoverRoleKey === String(r.id), 'role-disabled': !r.enabled }"
                @mouseenter="hoverRoleKey = String(r.id)"
                @mouseleave="hoverRoleKey = null"
              >
                <div class="role-head-box">
                  <div class="role-head-top">
                    <button
                      v-if="canInspectRole"
                      type="button"
                      class="role-head-link"
                      :title="t('role.matrixInspectRole')"
                      @click="jumpRoleInsight(r.id)"
                    >
                      <span>{{ r.name }}</span>
                      <span v-if="dirtyRoleKeys.has(String(r.id))" class="dirty-dot" />
                    </button>
                    <span v-else class="role-head-static">
                      <span>{{ r.name }}</span>
                      <span v-if="dirtyRoleKeys.has(String(r.id))" class="dirty-dot" />
                    </span>
                    <button
                      v-if="visibleRoles.length > 1"
                      type="button"
                      class="col-remove-btn"
                      :title="t('role.matrixRemoveRoleCol')"
                      :aria-label="t('role.matrixRemoveRoleCol')"
                      @click="removeRoleColumn(String(r.id))"
                    >
                      ×
                    </button>
                  </div>
                  <div class="role-head-meta">
                    <n-tag size="tiny" :bordered="false">{{ scopeText(r.scopeType) }}</n-tag>
                    <span class="role-holders">{{ t('role.matrixHoldersCount', { count: r.holderCount }) }}</span>
                  </div>
                </div>
              </th>
            </tr>
          </thead>
          <tbody>
            <tr
              v-for="row in rows"
              :key="row.key"
              :class="{ 'row-hover': hoverRowKey === row.key, 'row-diff': row.hasDiff }"
              @mouseenter="hoverRowKey = row.key"
              @mouseleave="hoverRowKey = null"
            >
              <td class="sticky-col menu-cell">
                <div class="menu-cell-wrap" :style="{ paddingLeft: `${row.depth * 18 + 8}px` }">
                  <div class="menu-cell-main">
                    <button
                      v-if="row.expandable"
                      type="button"
                      class="collapse-btn"
                      :aria-expanded="!collapsedKeys.has(row.key)"
                      :aria-label="row.menu.title"
                      @click="toggleRowCollapse(row.key)"
                    >
                      <span>{{ collapsedKeys.has(row.key) ? '▸' : '▾' }}</span>
                    </button>
                    <span v-else class="collapse-spacer" />
                    <n-tag
                      size="tiny"
                      :bordered="false"
                      :type="row.menu.type === MenuType.Catalog ? 'info' : row.menu.type === MenuType.Menu ? 'success' : 'default'"
                    >
                      {{
                        row.menu.type === MenuType.Catalog
                          ? t('menu.typeCatalog')
                          : row.menu.type === MenuType.Menu
                            ? t('menu.typeMenu')
                            : t('menu.typeButton')
                      }}
                    </n-tag>
                    <span class="menu-title-text">{{ row.menu.title }}</span>
                  </div>
                  <div v-if="row.menu.permission" class="menu-perm-code">{{ row.menu.permission }}</div>
                </div>
              </td>
              <td
                v-for="r in visibleRoles"
                :key="`${row.key}:${String(r.id)}`"
                class="check-cell"
                :class="{
                  'col-hover': hoverRoleKey === String(r.id),
                  'cell-checked': isChecked(r.id, row.key),
                  'cell-dirty': isCellDirty(r.id, row.key),
                }"
                @mouseenter="hoverRoleKey = String(r.id)"
                @mouseleave="hoverRoleKey = null"
              >
                <n-checkbox
                  :checked="isChecked(r.id, row.key)"
                  :disabled="!canEdit"
                  @update:checked="(val) => onToggleCell(r.id, row.key, val)"
                />
              </td>
            </tr>
          </tbody>
        </table>
      </div>
    </n-spin>

    <div v-if="changes.items.length > 0" class="unsaved-float">
      <span class="unsaved-text">
        {{ t('role.matrixUnsavedBar', { changes: changes.changedCellCount, roles: changes.items.length }) }}
      </span>
      <div class="unsaved-actions">
        <n-button size="small" :disabled="saving" @click="discardChanges">{{ t('role.matrixDiscard') }}</n-button>
        <n-button size="small" type="primary" :loading="saving" @click="saveChanges">{{ t('role.matrixSave') }}</n-button>
      </div>
    </div>
  </div>
</template>

<style scoped>
.matrix-wrap {
  position: relative;
  display: flex;
  flex-direction: column;
  gap: 10px;
}

.matrix-toolbar {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 8px;
  padding: 10px 14px;
  background: var(--color-bg-container);
  border: 1px solid var(--color-border);
  border-radius: var(--radius-lg);
}

.role-picker {
  width: 280px;
  max-width: 100%;
}

.role-count-hint {
  font-size: var(--font-size-xs);
  color: var(--color-text-tertiary);
  white-space: nowrap;
}

.toolbar-sep {
  width: 1px;
  height: 18px;
  background: var(--color-border);
  margin: 0 2px;
}

.diff-switch {
  display: inline-flex;
  align-items: center;
  gap: 6px;
  font-size: var(--font-size-sm);
  color: var(--color-text-secondary);
  cursor: pointer;
}

.diff-switch.disabled {
  opacity: 0.5;
  cursor: not-allowed;
}

.matrix-scroll {
  overflow: auto;
  max-height: 68vh;
  background: var(--color-bg-container);
  border: 1px solid var(--color-border);
  border-radius: var(--radius-lg);
}

.matrix-table {
  border-collapse: separate;
  border-spacing: 0;
  width: max-content;
  min-width: 100%;
  font-size: var(--font-size-sm);
}

.matrix-table th,
.matrix-table td {
  border-bottom: 1px solid var(--color-border);
  border-right: 1px solid var(--color-border);
}

.matrix-table thead th {
  position: sticky;
  top: 0;
  z-index: 4;
  background: var(--color-bg-elevated);
}

.sticky-col {
  position: sticky;
  left: 0;
  z-index: 3;
  background: var(--color-bg-container);
  min-width: 300px;
  max-width: 400px;
}

.row-diff .sticky-col {
  box-shadow: inset 3px 0 0 var(--color-warning);
}

.matrix-table thead th.head-corner {
  z-index: 6;
  padding: 12px 14px;
  text-align: left;
  font-weight: var(--font-weight-semibold);
}

.role-col-head {
  position: relative;
  min-width: 140px;
  padding: 8px 10px;
  text-align: center;
  vertical-align: middle;
}

.role-col-head.role-disabled {
  opacity: 0.65;
}

.role-head-box {
  display: flex;
  flex-direction: column;
  align-items: center;
  gap: 4px;
}

.role-head-top {
  display: inline-flex;
  align-items: center;
  gap: 4px;
}

.role-head-link,
.role-head-static {
  display: inline-flex;
  align-items: center;
  gap: 5px;
  border: none;
  background: transparent;
  padding: 0;
  font-weight: var(--font-weight-semibold);
  color: var(--color-text-primary);
}

.role-head-link {
  cursor: pointer;
}

.role-head-link:hover {
  color: var(--color-primary);
}

.dirty-dot {
  width: 6px;
  height: 6px;
  border-radius: 50%;
  background: var(--color-primary);
}

.col-remove-btn {
  border: none;
  background: transparent;
  color: var(--color-text-tertiary);
  font-size: var(--font-size-base);
  line-height: 1;
  padding: 0 3px;
  border-radius: 4px;
  cursor: pointer;
  opacity: 0;
  transition: opacity var(--motion-duration-feedback) var(--motion-ease-standard);
}

.role-col-head:hover .col-remove-btn,
.col-remove-btn:focus-visible {
  opacity: 1;
}

.col-remove-btn:hover {
  color: var(--color-danger);
  background: var(--color-danger-bg);
}

.role-head-meta {
  display: inline-flex;
  align-items: center;
  gap: 4px;
}

.role-holders {
  font-size: var(--font-size-xs);
  color: var(--color-text-tertiary);
}

.menu-cell {
  padding: 7px 10px;
}

.menu-cell-wrap {
  display: flex;
  flex-direction: column;
  gap: 2px;
}

.menu-cell-main {
  display: flex;
  align-items: center;
  gap: 6px;
}

.collapse-btn {
  display: inline-flex;
  align-items: center;
  justify-content: center;
  width: 18px;
  height: 18px;
  border: none;
  background: transparent;
  color: var(--color-text-secondary);
  cursor: pointer;
  flex-shrink: 0;
}

.collapse-spacer {
  width: 18px;
  flex-shrink: 0;
}

.menu-title-text {
  font-weight: var(--font-weight-medium);
  color: var(--color-text-primary);
  white-space: nowrap;
}

.menu-perm-code {
  padding-left: 24px;
  font-size: 11px;
  line-height: 1.35;
  font-family: var(--font-family-mono);
  color: var(--color-text-tertiary);
  overflow-wrap: anywhere;
  word-break: break-word;
}

.check-cell {
  position: relative;
  text-align: center;
  padding: 6px 8px;
}

.col-hover,
.row-hover td {
  background: var(--color-fill);
}

.check-cell.cell-checked {
  background: var(--color-primary-light);
}

.check-cell.cell-dirty {
  box-shadow: inset 0 0 0 1.5px var(--color-primary);
}

.unsaved-float {
  position: sticky;
  bottom: 12px;
  z-index: 10;
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 16px;
  padding: 12px 18px;
  background: var(--color-bg-elevated);
  border: 1px solid var(--color-primary);
  border-radius: var(--radius-lg);
  box-shadow: var(--shadow-2);
}

.unsaved-text {
  font-weight: var(--font-weight-medium);
  color: var(--color-text-primary);
}

.unsaved-actions {
  display: flex;
  align-items: center;
  gap: 8px;
}
</style>
