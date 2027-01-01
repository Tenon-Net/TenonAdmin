<script setup lang="ts">
// 角色管理 = ProTable CRUD(照职位范式)+ 两个专属抽屉:授权菜单(勾选菜单树)、数据范围(选范围类型 + 自定义机构)。
// 删角色会**物理**删掉用户↔角色关联(不可恢复)——所以删前先查一次持有人数当面告知,单删与批量删都盖到,
// 只给行内按钮加警告的话,勾选 + 批量删就绕过去了。
import { computed, h, onMounted, reactive, ref, shallowRef, useTemplateRef } from 'vue'
import {
  NButton, NSpace, NInput, NInputNumber, NSwitch, NForm, NFormItem, NSelect, NDropdown,
  useMessage, type FormInst, type FormRules,
} from 'naive-ui'
import { useI18n } from 'vue-i18n'
import { ProTable, type ProTableColumn, type ProTableInst } from 'tenon-naive-pro-table'
import AppIcon from '@/components/AppIcon.vue'
import FormContainer from '@/components/FormContainer/index.vue'
import StatusSwitch from '@/components/StatusSwitch/index.vue'
import OrgTreeSelect from '@/components/OrgTreeSelect/index.vue'
import UserPicker from '@/components/UserPicker/index.vue'
import GrantMenuTable from './components/GrantMenuTable.vue'
import RolePermissionMatrix from './components/RolePermissionMatrix.vue'
import { useConfirm } from '@/composables/useConfirm'
import { useBatchDelete } from '@/composables/useBatchDelete'
import { roleApi, menuApi, moduleApi, userApi } from '@/api'
import { useAuthStore } from '@/stores/auth'
import { translateError } from '@/utils/error'
import { DataScopeType, type ApiId, type ModuleRow, type RoleInput, type SysRole } from '@/types/api'
import type { MenuTreeNode } from '@/types/menu'
import type { RoleCopyInput } from '@/types/api'
import { parseCustomOrgIds } from './scopeIds'
import { createLatestRequest } from './latestRequest'

const { t } = useI18n()
const message = useMessage()
const { ask, confirm } = useConfirm()
const auth = useAuthStore()
const tableRef = useTemplateRef<ProTableInst<SysRole>>('tableRef')
const viewMode = shallowRef<'list' | 'matrix'>('list')
const matrixDirty = shallowRef(false)
const canMatrixView = computed(() => auth.hasPerm('GET:/api/v1/sys/rbac/insight/overview'))

async function switchViewMode(next: 'list' | 'matrix') {
  if (viewMode.value === next) return
  if (viewMode.value === 'matrix' && next === 'list' && matrixDirty.value) {
    const ok = await ask({ content: t('role.matrixLeaveConfirm') })
    if (!ok) return
    matrixDirty.value = false
  }
  viewMode.value = next
}

/** 「未分配」哨兵:雪花 id 无 0,用它表示 moduleId==null 的顶级目录分组。 */
const UNASSIGNED = 0
/** 授权抽屉的「所属应用」下拉数据源。 */
const modules = ref<ModuleRow[]>([])
const enabledModules = computed(() => modules.value.filter((m) => m.enabled))
onMounted(async () => {
  try {
    modules.value = await moduleApi.list()
  } catch {
    // 模块列表仅供授权抽屉的「所属应用」下拉;拉取失败不阻塞角色管理主流程。
  }
})

/**
 * 持有该角色的用户数。复用用户分页端点(Size=1 只要 total),不新开接口。
 * 查不到(如只有角色 CRUD、没有用户查询权限的管理员会 403)返回 null → 退回通用文案,不阻断删除:
 * 今天能删的人,改完照样能删,本次改动只加知情,不改变谁能删什么。
 */
async function countUsers(roleId: ApiId): Promise<number | null> {
  try {
    const { total } = await userApi.page({ page: 1, pageSize: 1, roleId })
    return total
  } catch {
    return null
  }
}

const { checkedKeys, hasSelection, run: batchDelete } = useBatchDelete({
  remove: roleApi.batchRemove,
  refresh: () => tableRef.value?.refresh(),
  successMsg: t('role.deleted'),
  content: async (ids) => {
    const counts = await Promise.all(ids.map(countUsers))
    if (counts.some((n) => n === null)) return t('common.batchDeleteConfirm', { count: ids.length })
    const users = counts.reduce<number>((sum, n) => sum + n!, 0)
    return users === 0
      ? t('common.batchDeleteConfirm', { count: ids.length })
      : t('role.batchDeleteWithUsers', { count: ids.length, users })
  },
})

async function askDelete(r: SysRole) {
  const n = await countUsers(r.id)
  const content =
    n === null
      ? t('role.deleteConfirm', { name: r.name })
      : n === 0
        ? t('role.deleteConfirmNoUsers', { name: r.name })
        : t('role.deleteConfirmWithUsers', { name: r.name, count: n })
  const ok = await confirm({ content, type: 'error', action: () => roleApi.remove(r.id), successMsg: t('role.deleted') })
  if (ok) tableRef.value?.refresh()
}

const toInput = (r: SysRole): RoleInput => ({ name: r.name, code: r.code, sort: r.sort, enabled: r.enabled, remark: r.remark ?? '', isDelegatable: r.isDelegatable ?? false })

const columns: ProTableColumn<SysRole>[] = [
  { type: 'selection' },
  { key: 'code', title: () => t('role.code') },
  { key: 'name', title: () => t('role.name'), search: true },
  { key: 'sort', title: () => t('role.sort'), width: 80 },
  {
    key: 'enabled',
    title: () => t('common.status'),
    width: 90,
    render: (r) =>
      h(StatusSwitch, {
        value: r.enabled,
        disabled: !auth.isSuperAdmin || !auth.hasPerm('PUT:/api/v1/sys/role/{id}'),
        request: (next: boolean) => roleApi.update(r.id, { ...toInput(r), enabled: next }),
        'onUpdate:value': (v: boolean) => {
          r.enabled = v
        },
      }),
  },
  { key: 'remark', title: () => t('role.remark'), ellipsis: { tooltip: true }, render: (r) => r.remark || '—' },
  {
    key: 'op',
    title: () => t('common.operation'),
    width: 240,
    hideInSetting: true,
    render: (r) => {
      // QA36:角色定义(编辑/删除)与角色授权面(授权菜单/数据范围)为超管专属;
      // 仅"授权用户"(角色指派面)对普通管理员开放(经 RoleGrantPolicy 收口校验)。
      const dropdownOptions = [
        auth.isSuperAdmin && auth.hasPerm('POST:/api/v1/sys/role/{id}/copy') ? { label: t('role.copy'), key: 'copy' } : null,
        auth.isSuperAdmin && auth.hasPerm('PUT:/api/v1/sys/role/menu') ? { label: t('role.grantMenus'), key: 'menus' } : null,
        auth.isSuperAdmin && auth.hasPerm('PUT:/api/v1/sys/role/datascope') ? { label: t('role.dataScope'), key: 'scope' } : null,
        auth.hasPerm('PUT:/api/v1/sys/role/users') ? { label: t('role.grantUsers'), key: 'users' } : null,
      ].filter((o): o is { label: string; key: string } => o !== null)
      return h(NSpace, { size: 4, wrapItem: false }, () => [
        auth.isSuperAdmin && auth.hasPerm('PUT:/api/v1/sys/role/{id}')
          ? h(NButton, { size: 'small', quaternary: true, type: 'primary', onClick: () => openEdit(r) }, () => t('common.edit'))
          : null,
        auth.isSuperAdmin && auth.hasPerm('DELETE:/api/v1/sys/role/{id}')
          ? h(NButton, { size: 'small', quaternary: true, type: 'error', onClick: () => askDelete(r) }, () => t('common.delete'))
          : null,
        dropdownOptions.length
          ? h(NDropdown, {
              options: dropdownOptions,
              onSelect: (key: string) => {
                if (key === 'copy') openCopy(r)
                else if (key === 'menus') openMenus(r)
                else if (key === 'scope') openScope(r)
                else openUsers(r)
              },
            }, () => h(NButton, { size: 'small', quaternary: true }, () => t('common.more')))
          : null,
      ])
    },
  },
]

// ── 新增/编辑弹窗 ──
const show = shallowRef(false)
const formRef = useTemplateRef<FormInst>('formRef')
const editingId = shallowRef<ApiId | null>(null)
const rules: FormRules = {
  code: { required: true, whitespace: true, message: () => t('role.codeRequired'), trigger: ['input', 'blur'] },
  name: { required: true, whitespace: true, message: () => t('role.nameRequired'), trigger: ['input', 'blur'] },
}
const blank = (): RoleInput => ({ name: '', code: '', sort: 0, enabled: true, remark: '', isDelegatable: false })
const form = reactive<RoleInput>(blank())

function openAdd() {
  editingId.value = null
  Object.assign(form, blank())
  show.value = true
}
function openEdit(r: SysRole) {
  editingId.value = r.id
  Object.assign(form, toInput(r))
  show.value = true
}
async function save() {
  await formRef.value?.validate()
  try {
    if (editingId.value === null) await roleApi.add({ ...form })
    else await roleApi.update(editingId.value, { ...form })
    message.success(t('role.saved'))
    await tableRef.value?.refresh()
  } catch (e) {
    message.error(translateError(e))
    return false
  }
}

// ── 授权菜单抽屉(分组表格 → 全量替换角色授权)──
const showMenus = shallowRef(false)
const menuTree = ref<MenuTreeNode[]>([])
const menuGranted = ref<ApiId[]>([])
const menuRoleId = shallowRef<ApiId | null>(null)
const defaultModuleId = shallowRef<ApiId>(UNASSIGNED)
const menuRequest = createLatestRequest()

async function openMenus(r: SysRole) {
  showMenus.value = false
  try {
    await menuRequest.run(
      () => Promise.all([
        menuApi.tree(),
        roleApi.getMenus(r.id),
        moduleApi.list().catch(() => modules.value),
      ]),
      ([tree, granted, latestModules]) => {
        modules.value = latestModules
        menuRoleId.value = r.id
        menuTree.value = tree
        menuGranted.value = granted
        const currentEnabled = auth.currentModuleId != null
          && enabledModules.value.some((m) => m.id === auth.currentModuleId)
          ? auth.currentModuleId
          : null
        defaultModuleId.value = currentEnabled ?? enabledModules.value[0]?.id ?? UNASSIGNED
        showMenus.value = true
      },
    )
  } catch (e) {
    message.error(translateError(e))
  }
}
function onMenuCheckedUpdate(ids: ApiId[]) {
  menuGranted.value = ids
}
async function saveMenus() {
  const roleId = menuRoleId.value
  if (roleId === null) return
  const granted = [...menuGranted.value]
  try {
    await roleApi.setMenus(roleId, granted)
    message.success(t('role.grantSaved'))
  } catch (e) {
    message.error(translateError(e))
    return false
  }
}

// ── 授权用户(UserPicker) ──
const userPickerRef = useTemplateRef<InstanceType<typeof UserPicker>>('userPickerRef')
const userRoleId = shallowRef<ApiId | null>(null)
let userInitialKeys = new Set<string>()
const userRequest = createLatestRequest()

async function openUsers(r: SysRole) {
  try {
    await userRequest.run(
      () => roleApi.getUsers(r.id),
      (ids) => {
        userRoleId.value = r.id
        userInitialKeys = new Set(ids.map((id) => String(id)))
        userPickerRef.value?.open(ids)
      },
    )
  } catch (e) {
    message.error(translateError(e))
  }
}
async function onUserConfirm(ids: ApiId[]) {
  const roleId = userRoleId.value
  if (roleId === null) return
  const selectedIds = [...ids]
  const explicitIds = selectedIds.filter((id) => !userInitialKeys.has(String(id)))
  try {
    if (explicitIds.length > 0) await roleApi.setUsers(roleId, selectedIds, explicitIds)
    else await roleApi.setUsers(roleId, selectedIds)
    // 连续保存时替换上一条同类成功提示,避免两条“用户授权已保存”同时挂在页面上。
    message.destroyAll()
    message.success(t('role.grantUsersSaved'))
  } catch (e) {
    message.error(translateError(e))
  }
}

// ── 数据范围抽屉 ──
const showScope = shallowRef(false)
const scopeRoleId = shallowRef<ApiId | null>(null)
const scopeForm = reactive<{ scopeType: DataScopeType; customOrgIds: ApiId[] }>({ scopeType: DataScopeType.Org, customOrgIds: [] })
const scopeRequest = createLatestRequest()
const isCustom = computed(() => scopeForm.scopeType === DataScopeType.Custom)
const scopeOptions = computed(() => [
  { label: t('role.scope.all'), value: DataScopeType.All },
  { label: t('role.scope.org'), value: DataScopeType.Org },
  { label: t('role.scope.orgAndChildren'), value: DataScopeType.OrgAndChildren },
  { label: t('role.scope.self'), value: DataScopeType.Self },
  { label: t('role.scope.custom'), value: DataScopeType.Custom },
])
async function openScope(r: SysRole) {
  showScope.value = false
  try {
    await scopeRequest.run(
      () => roleApi.getDataScope(r.id),
      (cfg) => {
        scopeRoleId.value = r.id
        scopeForm.scopeType = cfg?.scopeType ?? DataScopeType.Org
        scopeForm.customOrgIds = parseCustomOrgIds(cfg?.customOrgIds)
        showScope.value = true
      },
    )
  } catch (e) {
    message.error(translateError(e))
  }
}
async function saveScope() {
  const roleId = scopeRoleId.value
  if (roleId === null) return
  const scopeType = scopeForm.scopeType
  const customOrgIds = scopeType === DataScopeType.Custom ? [...scopeForm.customOrgIds] : undefined
  try {
    await roleApi.setDataScope(roleId, scopeType, customOrgIds)
    message.success(t('role.scopeSaved'))
  } catch (e) {
    message.error(translateError(e))
    return false
  }
}

// ── 复制角色弹窗 ──
const showCopy = shallowRef(false)
const copySourceId = shallowRef<ApiId | null>(null)
const copyForm = reactive<{ name: string; code: string; copyMenus: boolean; copyDataScope: boolean }>({
  name: '',
  code: '',
  copyMenus: true,
  copyDataScope: true,
})
function openCopy(r: SysRole) {
  copySourceId.value = r.id
  copyForm.name = `${r.name.slice(0, 61)}-副本`
  copyForm.code = `${r.code.slice(0, 59)}_copy`
  copyForm.copyMenus = true
  copyForm.copyDataScope = true
  showCopy.value = true
}
async function saveCopy() {
  if (copySourceId.value === null) return
  try {
    const body: RoleCopyInput = {
      name: copyForm.name.trim() || null,
      code: copyForm.code.trim() || null,
      copyMenus: copyForm.copyMenus,
      copyDataScope: copyForm.copyDataScope,
    }
    await roleApi.copy(copySourceId.value, body)
    message.success(t('role.copySuccess'))
    await tableRef.value?.refresh()
  } catch (e) {
    message.error(translateError(e))
    return false
  }
}
</script>

<template>
  <div v-if="canMatrixView" style="display: flex; justify-content: flex-end; margin-bottom: 10px">
    <n-space :size="6">
      <n-button
        size="small"
        :type="viewMode === 'list' ? 'primary' : 'default'"
        :secondary="viewMode !== 'list'"
        @click="switchViewMode('list')"
      >
        <template #icon><AppIcon icon="ph:list-dashes-duotone" :size="15" /></template>
        {{ t('role.viewList') }}
      </n-button>
      <n-button
        size="small"
        :type="viewMode === 'matrix' ? 'primary' : 'default'"
        :secondary="viewMode !== 'matrix'"
        @click="switchViewMode('matrix')"
      >
        <template #icon><AppIcon icon="ph:list-checks-duotone" :size="15" /></template>
        {{ t('role.viewMatrix') }}
      </n-button>
    </n-space>
  </div>

  <RolePermissionMatrix
    v-if="viewMode === 'matrix' && canMatrixView"
    @dirty-change="(v) => (matrixDirty = v)"
  />

  <ProTable
    v-else
    ref="tableRef"
    :columns="columns"
    :fetcher="roleApi.page"
    storage-key="sys-role"
    :checked-row-keys="checkedKeys"
    @update:checked-row-keys="(keys: (string | number)[]) => (checkedKeys = keys)"
    @error="(e) => message.error(translateError(e))"
  >
    <template #toolbar>
      <n-button v-if="auth.isSuperAdmin" v-auth="'POST:/api/v1/sys/role/add'" type="primary" @click="openAdd">
        <template #icon><AppIcon icon="ph:plus" :size="16" /></template>{{ t('common.add') }}
      </n-button>
      <n-button
        v-if="auth.isSuperAdmin"
        v-auth="'POST:/api/v1/sys/role/batch-delete'"
        type="error"
        :disabled="!hasSelection"
        @click="batchDelete"
      >
        <template #icon><AppIcon icon="ph:trash" :size="16" /></template>{{ t('common.batchDelete') }}
      </n-button>
    </template>
  </ProTable>

  <!-- 新增/编辑 -->
  <FormContainer
    v-model:show="show"
    :title="editingId === null ? t('role.addTitle') : t('role.editTitle')"
    :width="480"
    :on-confirm="save"
    :confirm-text="t('common.save')"
  >
    <n-form ref="formRef" :model="form" :rules="rules" label-placement="left" :label-width="80">
      <n-form-item :label="t('role.code')" path="code">
        <n-input v-model:value="form.code" :placeholder="t('role.code')" :disabled="editingId !== null" />
      </n-form-item>
      <n-form-item :label="t('role.name')" path="name">
        <n-input v-model:value="form.name" :placeholder="t('role.name')" />
      </n-form-item>
      <n-form-item :label="t('role.sort')">
        <n-input-number v-model:value="form.sort" :min="0" style="width: 160px" />
      </n-form-item>
      <n-form-item :label="t('role.remark')">
        <n-input v-model:value="(form.remark as string)" type="textarea" :rows="2" :placeholder="t('role.remark')" />
      </n-form-item>
      <n-form-item :label="t('common.status')">
        <n-switch v-model:value="form.enabled" />
      </n-form-item>
      <n-form-item v-if="auth.isSuperAdmin" :label="t('role.isDelegatable')">
        <n-switch v-model:value="(form.isDelegatable as boolean)" />
      </n-form-item>
    </n-form>
  </FormContainer>

  <!-- 授权菜单 -->
  <FormContainer
    v-model:show="showMenus"
    :title="t('role.grantMenus')"
    :width="820"
    :on-confirm="saveMenus"
    :confirm-text="t('common.save')"
  >
    <GrantMenuTable
      :tree="menuTree"
      :granted="menuGranted"
      :modules="enabledModules"
      :default-module-id="defaultModuleId"
      @update:checked="onMenuCheckedUpdate"
    />
  </FormContainer>

  <!-- 授权用户 -->
  <UserPicker ref="userPickerRef" @confirm="onUserConfirm" />

  <!-- 数据范围 -->
  <FormContainer
    v-model:show="showScope"
    :title="t('role.dataScope')"
    :width="480"
    :on-confirm="saveScope"
    :confirm-text="t('common.save')"
  >
    <n-form :model="scopeForm" label-placement="left" :label-width="90">
      <n-form-item :label="t('role.scopeType')">
        <n-select v-model:value="scopeForm.scopeType" :options="scopeOptions" />
      </n-form-item>
      <n-form-item v-if="isCustom" :label="t('role.customOrgs')">
        <OrgTreeSelect v-model:value="scopeForm.customOrgIds" multiple :placeholder="t('role.customOrgsHint')" />
      </n-form-item>
    </n-form>
  </FormContainer>

  <!-- 复制角色 -->
  <FormContainer
    v-model:show="showCopy"
    :title="t('role.copyTitle')"
    :width="480"
    :on-confirm="saveCopy"
    :confirm-text="t('common.confirm')"
  >
    <n-form :model="copyForm" label-placement="left" :label-width="110">
      <n-form-item :label="t('role.copyName')">
        <n-input v-model:value="copyForm.name" :placeholder="t('role.copyName')" :maxlength="64" />
      </n-form-item>
      <n-form-item :label="t('role.copyCode')">
        <n-input v-model:value="copyForm.code" :placeholder="t('role.copyCode')" :maxlength="64" />
      </n-form-item>
      <n-form-item :label="t('role.copyMenus')">
        <n-switch v-model:value="copyForm.copyMenus" />
      </n-form-item>
      <n-form-item :label="t('role.copyDataScope')">
        <n-switch v-model:value="copyForm.copyDataScope" />
      </n-form-item>
      <div style="font-size: var(--font-size-xs); color: var(--n-text-color-3); padding-left: 4px">
        {{ t('role.copyHint') }}
      </div>
    </n-form>
  </FormContainer>
</template>
