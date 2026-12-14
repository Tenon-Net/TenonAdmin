<script setup lang="ts">
// 字典管理 = 主从:左=类型 ProTable(CRUD),点击行选中 → 右=该类型的字典项(裸 n-data-table + CRUD)。
// 关键约束:右侧走管理端 dict/item/page(含停用项、带 id);下拉用的 dict/items/{code} 只回启用项且丢 id,不能复用。
// 任何类型/项的增删改后调 useDictStore().invalidate(code) 失效下拉缓存,变更即时生效。
import { computed, h, reactive, ref, shallowRef, useTemplateRef } from 'vue'
import {
  NButton, NCard, NSpace, NInput, NInputNumber, NPopconfirm, NForm, NFormItem, NDataTable, NEmpty, NSwitch,
  useMessage, type DataTableColumns, type FormInst, type FormRules,
} from 'naive-ui'
import { useI18n } from 'vue-i18n'
import { ProTable, type ProTableColumn, type ProTableInst } from 'tenon-naive-pro-table'
import AppIcon from '@/components/AppIcon.vue'
import FormContainer from '@/components/FormContainer/index.vue'
import StatusSwitch from '@/components/StatusSwitch/index.vue'
import { useConfirm } from '@/composables/useConfirm'
import { useBatchDelete } from '@/composables/useBatchDelete'
import { dictAdminApi } from '@/api'
import { useAuthStore } from '@/stores/auth'
import { useDictStore } from '@/stores/dict'
import { translateError } from '@/utils/error'
import type { DictItemInput, DictTypeInput, SysDictItem, SysDictType } from '@/types/api'

const { t } = useI18n()
const message = useMessage()
const { run } = useConfirm()
const authStore = useAuthStore()
const dictStore = useDictStore()
const typeTableRef = useTemplateRef<ProTableInst<SysDictType>>('typeTableRef')

// ── 主从选中态 + 右侧字典项 ──
const selectedType = ref<SysDictType | null>(null)
const items = ref<SysDictItem[]>([])
const itemsLoading = shallowRef(false)

async function loadItems() {
  const code = selectedType.value?.code
  if (!code) {
    items.value = []
    return
  }
  itemsLoading.value = true
  try {
    const list = await dictAdminApi.items(code)
    // 竞态守卫:await 期间用户可能已切换类型,过期响应不得覆盖当前选中项
    if (selectedType.value?.code === code) items.value = list
  } catch (e) {
    if (selectedType.value?.code === code) {
      message.error(translateError(e))
      items.value = []
    }
  } finally {
    if (selectedType.value?.code === code) itemsLoading.value = false
  }
}
async function selectType(r: SysDictType) {
  selectedType.value = r
  await loadItems()
}

// 批量删除:类型批删后清空选中类型 + 全量失效下拉缓存;项批删后仅重载右栏 + 失效缓存。
const { checkedKeys: typeCheckedKeys, hasSelection: typeHasSelection, run: typeBatchDelete } = useBatchDelete({
  remove: dictAdminApi.typeBatchRemove,
  refresh: () => {
    selectedType.value = null
    items.value = []
    dictStore.invalidate()
    typeTableRef.value?.refresh()
  },
  successMsg: t('dict.typeDeleted'),
})
const { checkedKeys: itemCheckedKeys, hasSelection: itemHasSelection, run: itemBatchDelete } = useBatchDelete({
  remove: dictAdminApi.itemBatchRemove,
  refresh: () => {
    dictStore.invalidate()
    loadItems()
  },
  successMsg: t('dict.itemDeleted'),
})

// ── 左:字典类型 ProTable ──
// 窄栏用 search.layout:'inline'(无卡片单行),按名称过滤走列声明式 search。
const typeToInput = (r: SysDictType): DictTypeInput => ({
  code: r.code, name: r.name, sort: r.sort, enabled: r.enabled, remark: r.remark ?? '',
})
const typeColumns: ProTableColumn<SysDictType>[] = [
  { type: 'selection', disabled: (r: SysDictType) => r.isSystem === true },
  { key: 'code', title: () => t('dict.code') },
  { key: 'name', title: () => t('dict.name'), search: true },
  { key: 'sort', title: () => t('dict.sort'), width: 70 },
  {
    key: 'enabled',
    title: () => t('common.status'),
    width: 90,
    // 包一层 stopPropagation:开关点击不得冒泡到行 onClick(否则误切选中类型)
    render: (r) =>
      h('div', { onClick: (e: Event) => e.stopPropagation() }, [
        h(StatusSwitch, {
          value: r.enabled,
          disabled: r.isSystem === true,
          request: (next: boolean) => dictAdminApi.typeUpdate(r.id, { ...typeToInput(r), enabled: next }),
          'onUpdate:value': (v: boolean) => {
            r.enabled = v
            dictStore.invalidate(r.code)
          },
        }),
      ]),
  },
  {
    key: 'op',
    title: () => t('common.operation'),
    width: 130,
    hideInSetting: true,
    // stopPropagation:操作按钮点击不得冒泡到行 onClick(否则误切选中类型)
    render: (r) =>
      h(NSpace, { size: 4, wrapItem: false, onClick: (e: Event) => e.stopPropagation() }, () => [
        authStore.hasPerm('PUT:/api/v1/sys/dict/type/{id}')
          ? h(NButton, { size: 'small', quaternary: true, type: 'primary', onClick: () => openTypeEdit(r) }, () => t('common.edit'))
          : null,
        authStore.hasPerm('DELETE:/api/v1/sys/dict/type/{id}')
          ? h(
              NPopconfirm,
              {
                disabled: r.isSystem === true,
                onPositiveClick: () =>
                  run(() => dictAdminApi.typeRemove(r.id), t('dict.typeDeleted')).then((ok) => {
                    if (!ok) return
                    dictStore.invalidate(r.code)
                    if (selectedType.value?.id === r.id) {
                      selectedType.value = null
                      items.value = []
                    }
                    typeTableRef.value?.refresh()
                  }),
              },
              {
                trigger: () => h(NButton, { size: 'small', quaternary: true, type: 'error', disabled: r.isSystem === true }, () => t('common.delete')),
                default: () => t('dict.typeDeleteConfirm', { name: r.name }),
              },
            )
          : null,
      ]),
  },
]

// ── 类型 新增/编辑弹窗 ──
const typeShow = shallowRef(false)
const typeFormRef = useTemplateRef<FormInst | null>('typeFormRef')
const typeEditing = shallowRef<SysDictType | null>(null)
const typeEditingId = computed(() => typeEditing.value?.id ?? null)
const typeRules: FormRules = {
  code: { required: true, whitespace: true, message: () => t('dict.codeRequired'), trigger: ['input', 'blur'] },
  name: { required: true, whitespace: true, message: () => t('dict.nameRequired'), trigger: ['input', 'blur'] },
}
const blankType = (): DictTypeInput => ({ code: '', name: '', sort: 0, enabled: true, remark: '' })
const typeForm = reactive<DictTypeInput>(blankType())

function openTypeAdd() {
  typeEditing.value = null
  Object.assign(typeForm, blankType())
  typeShow.value = true
}
function openTypeEdit(r: SysDictType) {
  typeEditing.value = r
  Object.assign(typeForm, typeToInput(r))
  typeShow.value = true
}
async function saveType() {
  await typeFormRef.value?.validate()
  try {
    if (typeEditingId.value === null) await dictAdminApi.typeAdd({ ...typeForm })
    else await dictAdminApi.typeUpdate(typeEditingId.value, { ...typeForm })
    dictStore.invalidate(typeForm.code)
    message.success(t('dict.typeSaved'))
    await typeTableRef.value?.refresh()
    // 若编辑的是当前选中类型,同步其名称/编码到右栏标题与后续项提交
    if (selectedType.value?.id === typeEditingId.value) Object.assign(selectedType.value, { name: typeForm.name })
  } catch (e) {
    message.error(translateError(e))
    return false
  }
}

// ── 右:字典项 表格 ──
const itemToInput = (r: SysDictItem): DictItemInput => ({
  dictTypeCode: r.dictTypeCode, label: r.label, value: r.value, sort: r.sort, enabled: r.enabled,
})
const itemColumns: DataTableColumns<SysDictItem> = [
  { type: 'selection', disabled: (r) => r.isSystem === true },
  { title: () => t('dict.itemLabel'), key: 'label' },
  { title: () => t('dict.itemValue'), key: 'value' },
  { title: () => t('dict.sort'), key: 'sort', width: 70 },
  {
    title: () => t('common.status'),
    key: 'enabled',
    width: 90,
    render: (r) =>
      h(StatusSwitch, {
        value: r.enabled,
        disabled: r.isSystem === true,
        request: (next: boolean) => dictAdminApi.itemUpdate(r.id, { ...itemToInput(r), enabled: next }),
        'onUpdate:value': (v: boolean) => {
          r.enabled = v
          dictStore.invalidate(r.dictTypeCode)
        },
      }),
  },
  {
    title: () => t('common.operation'),
    key: 'op',
    width: 130,
    render: (r) =>
      h(NSpace, { size: 4, wrapItem: false }, () => [
        authStore.hasPerm('PUT:/api/v1/sys/dict/item/{id}')
          ? h(NButton, { size: 'small', quaternary: true, type: 'primary', onClick: () => openItemEdit(r) }, () => t('common.edit'))
          : null,
        authStore.hasPerm('DELETE:/api/v1/sys/dict/item/{id}')
          ? h(
              NPopconfirm,
              {
                disabled: r.isSystem === true,
                onPositiveClick: () =>
                  run(() => dictAdminApi.itemRemove(r.id), t('dict.itemDeleted')).then((ok) => {
                    if (!ok) return
                    dictStore.invalidate(r.dictTypeCode)
                    loadItems()
                  }),
              },
              {
                trigger: () => h(NButton, { size: 'small', quaternary: true, type: 'error', disabled: r.isSystem === true }, () => t('common.delete')),
                default: () => t('dict.itemDeleteConfirm', { label: r.label }),
              },
            )
          : null,
      ]),
  },
]

// ── 字典项 新增/编辑弹窗 ──
const itemShow = shallowRef(false)
const itemFormRef = useTemplateRef<FormInst | null>('itemFormRef')
const itemEditing = shallowRef<SysDictItem | null>(null)
const itemEditingId = computed(() => itemEditing.value?.id ?? null)
const itemRules: FormRules = {
  label: { required: true, whitespace: true, message: () => t('dict.itemLabelRequired'), trigger: ['input', 'blur'] },
  value: { required: true, whitespace: true, message: () => t('dict.itemValueRequired'), trigger: ['input', 'blur'] },
}
const blankItem = (): DictItemInput => ({ dictTypeCode: '', label: '', value: '', sort: 0, enabled: true })
const itemForm = reactive<DictItemInput>(blankItem())

function openItemAdd() {
  if (!selectedType.value) return
  itemEditing.value = null
  Object.assign(itemForm, blankItem(), { dictTypeCode: selectedType.value.code })
  itemShow.value = true
}
function openItemEdit(r: SysDictItem) {
  itemEditing.value = r
  Object.assign(itemForm, itemToInput(r))
  itemShow.value = true
}
async function saveItem() {
  await itemFormRef.value?.validate()
  try {
    if (itemEditingId.value === null) await dictAdminApi.itemAdd({ ...itemForm })
    else await dictAdminApi.itemUpdate(itemEditingId.value, { ...itemForm })
    dictStore.invalidate(itemForm.dictTypeCode)
    message.success(t('dict.itemSaved'))
    await loadItems()
  } catch (e) {
    message.error(translateError(e))
    return false
  }
}
</script>

<template>
  <div class="dict-layout">
    <n-card class="dict-pane" :bordered="true">
      <ProTable
        ref="typeTableRef"
        :columns="typeColumns"
        :fetcher="dictAdminApi.typePage"
        :search="{ layout: 'inline' }"
        storage-key="sys-dict-type"
        :active-row-key="selectedType?.id ?? null"
        :row-props="() => ({ style: 'cursor: pointer' })"
        :checked-row-keys="typeCheckedKeys"
        @row-click="(row: SysDictType) => selectType(row)"
        @update:checked-row-keys="(keys: (string | number)[]) => (typeCheckedKeys = keys)"
        @error="(e) => message.error(translateError(e))"
      >
        <template #toolbar>
          <n-button v-auth="'POST:/api/v1/sys/dict/type'" type="primary" @click="openTypeAdd">
            <template #icon><AppIcon icon="ph:plus" :size="16" /></template>{{ t('common.add') }}
          </n-button>
          <n-button
            v-auth="'POST:/api/v1/sys/dict/type/batch-delete'"
            type="error"
            :disabled="!typeHasSelection"
            @click="typeBatchDelete"
          >
            <template #icon><AppIcon icon="ph:trash" :size="16" /></template>{{ t('common.batchDelete') }}
          </n-button>
        </template>
      </ProTable>
    </n-card>

    <n-card v-if="selectedType" class="dict-pane" :bordered="true" :title="t('dict.itemsOf', { name: selectedType.name })">
      <template #header-extra>
        <n-space :size="8">
          <n-button
            v-auth="'POST:/api/v1/sys/dict/item/batch-delete'"
            size="small"
            type="error"
            :disabled="!itemHasSelection"
            @click="itemBatchDelete"
          >
            <template #icon><AppIcon icon="ph:trash" :size="15" /></template>{{ t('common.batchDelete') }}
          </n-button>
          <n-button v-auth="'POST:/api/v1/sys/dict/item'" size="small" type="primary" @click="openItemAdd">
            <template #icon><AppIcon icon="ph:plus" :size="15" /></template>{{ t('dict.addItem') }}
          </n-button>
        </n-space>
      </template>
      <n-data-table
        :columns="itemColumns"
        :data="items"
        :loading="itemsLoading"
        :row-key="(r: SysDictItem) => r.id"
        :checked-row-keys="itemCheckedKeys"
        size="small"
        @update:checked-row-keys="(keys: (string | number)[]) => (itemCheckedKeys = keys)"
      />
    </n-card>
    <n-card v-else class="dict-pane" :bordered="true">
      <n-empty :description="t('dict.selectTypeHint')" style="padding: 48px 0" />
    </n-card>
  </div>

  <FormContainer
    v-model:show="typeShow"
    :title="typeEditingId === null ? t('dict.addTypeTitle') : t('dict.editTypeTitle')"
    :width="480"
    :on-confirm="saveType"
    :confirm-text="t('common.save')"
  >
    <n-form ref="typeFormRef" :model="typeForm" :rules="typeRules" label-placement="left" :label-width="80">
      <n-form-item :label="t('dict.code')" path="code">
        <n-input v-model:value="typeForm.code" :placeholder="t('dict.code')" :disabled="typeEditingId !== null" />
      </n-form-item>
      <n-form-item :label="t('dict.name')" path="name">
        <n-input v-model:value="typeForm.name" :placeholder="t('dict.name')" />
      </n-form-item>
      <n-form-item :label="t('dict.sort')">
        <n-input-number v-model:value="typeForm.sort" :min="0" style="width: 160px" />
      </n-form-item>
      <n-form-item :label="t('dict.remark')">
        <n-input v-model:value="(typeForm.remark as string)" type="textarea" :autosize="{ minRows: 2 }" />
      </n-form-item>
      <n-form-item :label="t('common.status')">
        <n-switch v-model:value="typeForm.enabled" :disabled="typeEditing?.isSystem === true" />
      </n-form-item>
    </n-form>
  </FormContainer>

  <FormContainer
    v-model:show="itemShow"
    :title="itemEditingId === null ? t('dict.addItemTitle') : t('dict.editItemTitle')"
    :width="480"
    :on-confirm="saveItem"
    :confirm-text="t('common.save')"
  >
    <n-form ref="itemFormRef" :model="itemForm" :rules="itemRules" label-placement="left" :label-width="80">
      <n-form-item :label="t('dict.itemLabel')" path="label">
        <n-input v-model:value="itemForm.label" :placeholder="t('dict.itemLabel')" />
      </n-form-item>
      <n-form-item :label="t('dict.itemValue')" path="value">
        <n-input v-model:value="itemForm.value" :placeholder="t('dict.itemValue')" :disabled="itemEditing?.isSystem === true" />
      </n-form-item>
      <n-form-item :label="t('dict.sort')">
        <n-input-number v-model:value="itemForm.sort" :min="0" style="width: 160px" />
      </n-form-item>
      <n-form-item :label="t('common.status')">
        <n-switch v-model:value="itemForm.enabled" :disabled="itemEditing?.isSystem === true" />
      </n-form-item>
    </n-form>
  </FormContainer>
</template>

<style scoped>
.dict-layout {
  display: flex;
  flex-wrap: wrap;
  gap: var(--gap-card);
  align-items: stretch;
}
.dict-pane {
  flex: 1 1 380px;
  min-width: 0;
}
</style>
