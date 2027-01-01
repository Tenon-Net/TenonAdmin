<script setup lang="ts">
// 用户「新增/编辑」弹窗 —— 从 user/index.vue 抽出。职位/角色/主管下拉由父页拉好经 props 传入(避免重复请求);
// 编辑回显走 userApi.detail 拿 roleIds;保存后 emit('saved') 交回父页刷新表格。
// 新增留空口令时后端生成随机强口令,经 emit('passwordGenerated') 交回父页用同一结果弹层展示(明文仅此一次)。
import { computed, reactive, ref, shallowRef, useTemplateRef } from 'vue'
import {
  NButton, NDatePicker, NInput, NForm, NFormItemGi, NGrid, NSelect, NSpace, NSwitch, NText,
  useMessage, type FormInst, type FormRules,
} from 'naive-ui'
import { useI18n } from 'vue-i18n'
import AppIcon from '@/components/AppIcon.vue'
import PasswordStrength from '@/components/PasswordStrength/index.vue'
import FormContainer from '@/components/FormContainer/index.vue'
import OrgTreeSelect from '@/components/OrgTreeSelect/index.vue'
import DictSelect from '@/components/DictSelect/index.vue'
import ImageUpload from '@/components/ImageUpload/index.vue'
import { userApi } from '@/api'
import { translateError } from '@/utils/error'
import {
  addDaysTimestamp,
  buildUserRoleAssignments,
  hydrateRoleExpiries,
  isDateBeforeToday,
  roleIdKey,
} from '../roleAssignments'
import type { AddUserInput, ApiId, UpdateUserInput, UserItem, UserSecondaryOrgInput } from '@/types/api'

const props = defineProps<{
  positionOptions: { label: string; value: ApiId }[]
  roleOptions: { label: string; value: ApiId }[]
  directorOptions: { label: string; value: ApiId }[]
}>()
const emit = defineEmits<{
  (e: 'saved'): void
  (e: 'passwordGenerated', pwd: string): void
}>()

const { t } = useI18n()
const message = useMessage()

// 头像首字母兜底(列表页亦有一份同名工具,各自 3 字符不值得上提)。
const initial = (name?: string | null) => (name || '?').slice(0, 1)

const show = shallowRef(false)
const formRef = useTemplateRef<FormInst | null>('formRef')
const editingId = shallowRef<ApiId | null>(null)
const sensitiveMasked = shallowRef(false)
const rules: FormRules = {
  account: { required: true, whitespace: true, message: () => t('user.accountRequired'), trigger: ['input', 'blur'] },
  name: { required: true, whitespace: true, message: () => t('user.nameRequired'), trigger: ['input', 'blur'] },
  // 手机/邮箱选填,填了才校验格式(前端信任边界;后端存自由字符串);脱敏只读回显时跳过格式校验以便保存其余字段
  phone: {
    validator: (_r, v: string) =>
      (editingId.value !== null && sensitiveMasked.value) || !v || /^1[3-9]\d{9}$/.test(v),
    message: () => t('user.phoneInvalid'),
    trigger: ['input', 'blur'],
  },
  email: {
    validator: (_r, v: string) =>
      (editingId.value !== null && sensitiveMasked.value) || !v || /^[^@\s]+@[^@\s]+\.[^@\s]+$/.test(v),
    message: () => t('user.emailInvalid'),
    trigger: ['input', 'blur'],
  },
}
interface UserForm {
  account: string
  password: string
  name: string
  nickname: string
  phone: string
  tel: string
  email: string
  gender: string | null
  avatar: string | null
  orgId: ApiId | null
  positionId: ApiId | null
  directorId: ApiId | null
  enabled: boolean
  remark: string
  forceTotp: boolean
  totpEnabled: boolean
  roleIds: ApiId[]
}
const blank = (): UserForm => ({
  account: '', password: '', name: '', nickname: '', phone: '', tel: '', email: '',
  gender: null, avatar: null, orgId: null, positionId: null, directorId: null,
  enabled: true, remark: '', forceTotp: false, totpEnabled: false, roleIds: [],
})
const form = reactive<UserForm>(blank())
const roleExpiries = reactive<Record<string, number | null>>({})

interface SecondaryOrgRow {
  key: number
  orgId: ApiId | null
  positionId: ApiId | null
}
let nextSecondaryKey = 1
const secondaryOrgRows = ref<SecondaryOrgRow[]>([])

function addSecondaryOrgRow() {
  secondaryOrgRows.value.push({ key: nextSecondaryKey++, orgId: null, positionId: null })
}

function removeSecondaryOrgRow(key: number) {
  secondaryOrgRows.value = secondaryOrgRows.value.filter((row) => row.key !== key)
}

function buildSecondaryOrgsPayload(): UserSecondaryOrgInput[] | null {
  const seen = new Set<string>()
  const primaryKey = form.orgId != null ? String(form.orgId) : null
  const result: UserSecondaryOrgInput[] = []
  for (const row of secondaryOrgRows.value) {
    if (row.orgId == null) continue
    const key = String(row.orgId)
    if ((primaryKey !== null && key === primaryKey) || seen.has(key))
      return null
    seen.add(key)
    result.push({ orgId: row.orgId, positionId: row.positionId ?? null })
  }
  return result
}

const roleLabelMap = computed(() => {
  const map = new Map<string, string>()
  for (const opt of props.roleOptions) map.set(roleIdKey(opt.value), opt.label)
  return map
})

const selectedRoleItems = computed(() =>
  form.roleIds.map((id) => {
    const key = roleIdKey(id)
    return { id, key, label: roleLabelMap.value.get(key) ?? key }
  }),
)

function resetRoleExpiries(next: Record<string, number | null> = {}) {
  for (const k of Object.keys(roleExpiries)) delete roleExpiries[k]
  Object.assign(roleExpiries, next)
}

function setRoleExpiry(key: string, ts: number | null) {
  roleExpiries[key] = ts
}

function openAdd() {
  editingId.value = null
  sensitiveMasked.value = false
  Object.assign(form, blank())
  resetRoleExpiries()
  secondaryOrgRows.value = []
  show.value = true
}
/** 编辑:先取 detail(拿 roleIds + roleAssignments 回显),成功再开弹层;失败弹码不开。 */
async function openEdit(r: UserItem) {
  try {
    const d = await userApi.detail(r.id)
    editingId.value = r.id
    sensitiveMasked.value = Boolean(d.sensitiveMasked)
    Object.assign(form, {
      account: d.account, password: '', name: d.name,
      nickname: d.nickname ?? '', phone: d.phone ?? '', tel: d.tel ?? '', email: d.email ?? '',
      gender: d.gender ?? null, avatar: d.avatar ?? null,
      orgId: d.orgId ?? null, positionId: d.positionId ?? null, directorId: d.directorId ?? null,
      enabled: d.enabled, remark: d.remark ?? '', forceTotp: !!d.forceTotp, totpEnabled: !!d.totpEnabled,
      roleIds: d.roleIds ?? [],
    })
    resetRoleExpiries(hydrateRoleExpiries(d.roleAssignments))
    secondaryOrgRows.value = (d.secondaryOrgs ?? []).map((item) => ({
      key: nextSecondaryKey++,
      orgId: item.orgId,
      positionId: item.positionId ?? null,
    }))
    show.value = true
  } catch (e) {
    message.error(translateError(e))
  }
}
defineExpose({ openAdd, openEdit })

async function save() {
  await formRef.value?.validate()
  const secondaryOrgs = buildSecondaryOrgsPayload()
  if (secondaryOrgs === null) {
    message.warning(t('user.secondaryOrgDuplicate'))
    return false
  }
  const roleAssignments = buildUserRoleAssignments(form.roleIds, roleExpiries)
  try {
    if (editingId.value === null) {
      const body: AddUserInput = {
        account: form.account,
        password: form.password || undefined, // 留空 → 省略字段 → 后端生成随机强口令(明文经出参回传)
        name: form.name,
        nickname: form.nickname || null, phone: form.phone || null, tel: form.tel.trim() || null, email: form.email || null,
        gender: form.gender, avatar: form.avatar,
        orgId: form.orgId, positionId: form.positionId, directorId: form.directorId, enabled: form.enabled,
        remark: form.remark.trim() || null,
        forceTotp: form.forceTotp,
        roleIds: form.roleIds,
        roleAssignments,
        secondaryOrgs,
      }
      const out = await userApi.add(body)
      // 管理员没自己指定口令时,系统生成的随机口令只有这一次机会展示——不弹出来这个号谁也登不进去。
      // 交回父页用重置密码那套只读+复制弹层(同一语义:明文仅供管理员当场转达)。
      if (!form.password) emit('passwordGenerated', out.initialPassword)
    } else {
      const body: UpdateUserInput = {
        name: form.name,
        nickname: form.nickname || null,
        phone: sensitiveMasked.value ? null : form.phone || null,
        tel: sensitiveMasked.value ? undefined : form.tel.trim() || null,
        email: sensitiveMasked.value ? null : form.email || null,
        gender: form.gender, avatar: form.avatar,
        orgId: form.orgId, positionId: form.positionId, directorId: form.directorId, enabled: form.enabled,
        remark: form.remark.trim() || null,
        forceTotp: form.forceTotp,
        preserveSensitiveFields: sensitiveMasked.value,
        roleIds: form.roleIds,
        roleAssignments,
        secondaryOrgs,
      }
      await userApi.update(editingId.value, body)
    }
    message.success(t('user.saved'))
    emit('saved')
  } catch (e) {
    message.error(translateError(e))
    return false
  }
}
</script>

<template>
  <FormContainer
    v-model:show="show"
    :title="editingId === null ? t('user.addTitle') : t('user.editTitle')"
    :width="720"
    :on-confirm="save"
    :confirm-text="t('common.save')"
  >
    <!-- 两列栅格:相关字段成对排,头像整行(span 2);账号编辑时禁改并占整行 -->
    <n-form ref="formRef" :model="form" :rules="rules" label-placement="left" :label-width="96">
      <n-grid :cols="2" :x-gap="16">
        <n-form-item-gi :span="editingId === null ? 1 : 2" :label="t('user.account')" path="account">
          <n-input v-model:value="form.account" :disabled="editingId !== null" :placeholder="t('user.account')" />
        </n-form-item-gi>
        <n-form-item-gi v-if="editingId === null" :label="t('user.password')">
          <div class="pw-field">
            <n-input v-model:value="form.password" type="password" show-password-on="click" :placeholder="t('user.passwordHint')" />
            <PasswordStrength :value="form.password" />
          </div>
        </n-form-item-gi>
        <n-form-item-gi :label="t('user.name')" path="name">
          <n-input v-model:value="form.name" :placeholder="t('user.name')" />
        </n-form-item-gi>
        <n-form-item-gi :label="t('user.nickname')">
          <n-input v-model:value="form.nickname" :placeholder="t('user.nicknamePlaceholder')" />
        </n-form-item-gi>
        <n-form-item-gi :label="t('user.gender')">
          <DictSelect v-model:value="form.gender" type-code="gender" clearable :placeholder="t('user.genderPlaceholder')" />
        </n-form-item-gi>
        <n-form-item-gi
          :label="t('user.phone')"
          path="phone"
          :feedback="editingId !== null && sensitiveMasked ? t('user.sensitiveMaskedHint') : undefined"
        >
          <n-input v-model:value="form.phone" :disabled="editingId !== null && sensitiveMasked" :placeholder="t('user.phonePlaceholder')" />
        </n-form-item-gi>
        <n-form-item-gi
          :label="t('user.tel')"
          :feedback="editingId !== null && sensitiveMasked ? t('user.sensitiveMaskedHint') : undefined"
        >
          <n-input
            v-model:value="form.tel"
            :input-props="{ inputmode: 'tel' }"
            :maxlength="32"
            :disabled="editingId !== null && sensitiveMasked"
            :placeholder="t('user.telPlaceholder')"
          />
        </n-form-item-gi>
        <n-form-item-gi
          :label="t('user.email')"
          path="email"
          :feedback="editingId !== null && sensitiveMasked ? t('user.sensitiveMaskedHint') : undefined"
        >
          <n-input v-model:value="form.email" :disabled="editingId !== null && sensitiveMasked" :placeholder="t('user.emailPlaceholder')" />
        </n-form-item-gi>
        <n-form-item-gi :label="t('user.org')">
          <OrgTreeSelect v-model:value="form.orgId" :placeholder="t('user.orgPlaceholder')" />
        </n-form-item-gi>
        <n-form-item-gi :label="t('user.position')">
          <n-select v-model:value="form.positionId" :options="props.positionOptions" clearable :placeholder="t('user.positionPlaceholder')" />
        </n-form-item-gi>
        <n-form-item-gi :span="2" :label="t('user.secondaryOrgs')">
          <div class="secondary-org-list">
            <div v-for="row in secondaryOrgRows" :key="row.key" class="secondary-org-row">
              <OrgTreeSelect
                v-model:value="row.orgId"
                size="small"
                style="flex: 1; min-width: 170px"
                :placeholder="t('user.secondaryOrgPlaceholder')"
              />
              <n-select
                v-model:value="row.positionId"
                :options="props.positionOptions"
                size="small"
                clearable
                style="flex: 1; min-width: 150px"
                :placeholder="t('user.secondaryPositionPlaceholder')"
              />
              <n-button size="small" quaternary type="error" :aria-label="t('common.delete')" @click="removeSecondaryOrgRow(row.key)">
                <template #icon>
                  <AppIcon icon="ph:trash" :size="14" />
                </template>
              </n-button>
            </div>
            <div>
              <n-button size="tiny" dashed @click="addSecondaryOrgRow">
                <template #icon>
                  <AppIcon icon="ph:plus" :size="14" />
                </template>
                {{ t('user.addSecondaryOrg') }}
              </n-button>
            </div>
          </div>
        </n-form-item-gi>
        <n-form-item-gi :label="t('user.director')">
          <n-select v-model:value="form.directorId" :options="props.directorOptions" clearable filterable :placeholder="t('user.directorPlaceholder')" />
        </n-form-item-gi>
        <n-form-item-gi :label="t('user.roles')">
          <n-select v-model:value="form.roleIds" :options="props.roleOptions" multiple clearable :placeholder="t('user.rolesPlaceholder')" />
        </n-form-item-gi>
        <n-form-item-gi v-if="selectedRoleItems.length > 0" :span="2" :label="t('user.roleExpiry')">
          <div class="role-expiry-list">
            <div v-for="item in selectedRoleItems" :key="item.key" class="role-expiry-row">
              <n-text class="role-expiry-name">{{ item.label }}</n-text>
              <n-space :size="6" align="center" :wrap="false">
                <n-date-picker
                  type="datetime"
                  size="small"
                  clearable
                  :value="roleExpiries[item.key] ?? null"
                  :is-date-disabled="(ts: number) => isDateBeforeToday(ts)"
                  :placeholder="t('user.roleExpiryPlaceholder')"
                  style="width: 210px"
                  @update:value="(v) => setRoleExpiry(item.key, v)"
                />
                <n-button size="tiny" secondary @click="setRoleExpiry(item.key, addDaysTimestamp(7))">
                  {{ t('user.roleExpiryPreset7d') }}
                </n-button>
                <n-button size="tiny" secondary @click="setRoleExpiry(item.key, addDaysTimestamp(30))">
                  {{ t('user.roleExpiryPreset30d') }}
                </n-button>
                <n-button
                  v-if="roleExpiries[item.key] != null"
                  size="tiny"
                  quaternary
                  @click="setRoleExpiry(item.key, null)"
                >
                  {{ t('user.roleExpiryClear') }}
                </n-button>
              </n-space>
            </div>
          </div>
        </n-form-item-gi>
        <n-form-item-gi :label="t('common.status')">
          <n-switch v-model:value="form.enabled" />
        </n-form-item-gi>
        <n-form-item-gi :label="t('user.forceTotp')">
          <n-switch v-model:value="form.forceTotp" />
        </n-form-item-gi>
        <n-form-item-gi v-if="editingId !== null" :label="t('user.totpBound')">
          <n-switch :value="form.totpEnabled" disabled />
        </n-form-item-gi>
        <n-form-item-gi :span="2" :label="t('user.remark')">
          <n-input
            v-model:value="form.remark"
            type="textarea"
            :rows="2"
            :maxlength="256"
            show-count
            :placeholder="t('user.remarkPlaceholder')"
          />
        </n-form-item-gi>
        <n-form-item-gi :span="2" :label="t('user.avatar')">
          <ImageUpload
            v-model:value="form.avatar"
            shape="circle"
            :size="56"
            crop
            :placeholder-text="initial(form.name)"
          />
        </n-form-item-gi>
      </n-grid>
    </n-form>
  </FormContainer>
</template>

<style scoped>
/* 密码框 + 强度条竖排(表单为 label-left 横排,此格内需纵向堆叠) */
.pw-field {
  flex: 1;
  min-width: 0;
}
.role-expiry-list {
  display: flex;
  flex-direction: column;
  gap: 8px;
  width: 100%;
  padding: 8px 10px;
  border-radius: 6px;
  background: var(--n-color-embedded);
}
.role-expiry-row {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 10px;
  flex-wrap: wrap;
}
.role-expiry-name {
  font-size: var(--font-size-sm);
  font-weight: 500;
}
.secondary-org-list {
  display: flex;
  flex-direction: column;
  gap: 8px;
  width: 100%;
}
.secondary-org-row {
  display: flex;
  align-items: center;
  gap: 8px;
  width: 100%;
}
</style>
