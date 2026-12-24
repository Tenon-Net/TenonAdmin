<script setup lang="ts">
/**
 * 流程监控。菜单 component 填 `workflow/monitor/index`。
 * 参与筛选是业务过滤,不是数据权限;行点击进同一详情;工具栏提供外发死信查看与重放。
 */
import { h, onActivated, ref, shallowRef, useTemplateRef } from 'vue'
import { useRouter } from 'vue-router'
import {
  NButton, NDrawer, NDrawerContent, NDropdown, NEmpty, NList, NListItem,
  NSpace, NSpin, NTag, useMessage,
} from 'naive-ui'
import { useI18n } from 'vue-i18n'
import { ProTable, type ProTableColumn, type ProTableInst } from 'tenon-naive-pro-table'
import AppIcon from '@/components/AppIcon.vue'
import UserSelect from '@/components/UserSelect/index.vue'
import { wfInstanceApi, wfOutboxApi } from '@/api'
import { useAuthStore } from '@/stores/auth'
import { translateError } from '@/utils/error'
import type { WfInstanceListItem, WfOutboxItem } from '@/types/workflow'
import { normalizeWfId, wfInstanceDetailPath, type WfId } from '@/workflow/id'
import { displayedInstanceStatusKey, displayedInstanceStatusTagType } from '@/workflow/statusLabels'
import WfAdminActionModal, { type WfAdminInterventionKind } from './WfAdminActionModal.vue'

const { t } = useI18n()
const router = useRouter()
const message = useMessage()
const authStore = useAuthStore()
const tableRef = useTemplateRef<ProTableInst<WfInstanceListItem>>('tableRef')
const adminModalRef = useTemplateRef<InstanceType<typeof WfAdminActionModal>>('adminModalRef')

const skipRefresh = shallowRef(true)
onActivated(() => {
  if (skipRefresh.value) {
    skipRefresh.value = false
    return
  }
  void tableRef.value?.refresh()
})

const adminPerm: Record<WfAdminInterventionKind, string> = {
  transfer: 'POST:/api/v1/workflow/instance/force-transfer',
  terminate: 'POST:/api/v1/workflow/instance/terminate',
  skip: 'POST:/api/v1/workflow/instance/skip',
  forceReturn: 'POST:/api/v1/workflow/instance/force-return',
}

function adminActionLabel(kind: WfAdminInterventionKind): string {
  if (kind === 'transfer') return t('workflow.monitor.forceTransfer')
  if (kind === 'forceReturn') return t('workflow.monitor.forceReturn')
  return t(`workflow.monitor.${kind}`)
}

function isRunning(r: WfInstanceListItem) {
  return Number(r.status) === 1
}

function openDetail(r: WfInstanceListItem) {
  if (r.id == null) return
  const path = wfInstanceDetailPath(r.id)
  if (path == null) {
    message.warning(t('workflow.monitor.unsafeId'))
    return
  }
  void router.push(path)
}

function statusLabel(row: WfInstanceListItem | undefined): string {
  return t(`workflow.status.${displayedInstanceStatusKey(row)}`)
}

const statusType = displayedInstanceStatusTagType

// 外发死信监控抽屉(status=3 表示重试耗尽/失败的死信消息)
const outboxOpen = shallowRef(false)
const outboxLoading = shallowRef(false)
const replayingId = shallowRef<string | null>(null)
const outboxItems = ref<WfOutboxItem[]>([])

async function loadOutbox() {
  outboxLoading.value = true
  try {
    const res = await wfOutboxApi.page({ page: 1, pageSize: 50, status: 3 })
    outboxItems.value = res.items ?? []
  } catch (e) {
    message.error(translateError(e))
  } finally {
    outboxLoading.value = false
  }
}

function openOutbox() {
  outboxOpen.value = true
  void loadOutbox()
}

async function replayOutbox(item: WfOutboxItem) {
  const id = normalizeWfId(item.id)
  if (id == null) return
  replayingId.value = String(id)
  try {
    await wfOutboxApi.replay(id)
    message.success(t('common.success'))
    await loadOutbox()
  } catch (e) {
    message.error(translateError(e))
  } finally {
    replayingId.value = null
  }
}

const columns: ProTableColumn<WfInstanceListItem>[] = [
  { key: 'definitionName', title: () => t('workflow.monitor.definition'), minWidth: 160, ellipsis: { tooltip: true } },
  {
    key: 'version',
    title: () => t('workflow.monitor.version'),
    width: 80,
    align: 'center',
    render: (r) => (r.version == null ? '—' : `v${r.version}`),
  },
  {
    key: 'starterUserId',
    title: () => t('workflow.monitor.starter'),
    width: 140,
    search: {
      key: 'starterUserId',
      label: () => t('workflow.monitor.starter'),
      render: ({ value, setValue, search }) =>
        h(UserSelect, {
          source: 'workflow',
          value: value as WfId | null,
          clearable: true,
          placeholder: t('workflow.monitor.starter'),
          'onUpdate:value': (v: WfId | null) => {
            setValue(v)
            search()
          },
        }),
    },
    render: (r) => r.starterName?.trim() || '—',
  },
  {
    key: 'currentNodeSummary',
    title: () => t('workflow.monitor.currentNode'),
    minWidth: 170,
    ellipsis: { tooltip: true },
    render: (r) => r.currentNodeSummary?.trim() || '—',
  },
  {
    key: 'actorUserId',
    title: () => t('workflow.monitor.actor'),
    width: 1,
    hideInTable: true,
    hideInSetting: true,
    search: {
      key: 'actorUserId',
      label: () => t('workflow.monitor.actor'),
      render: ({ value, setValue, search }) =>
        h(UserSelect, {
          source: 'workflow',
          value: value as WfId | null,
          clearable: true,
          placeholder: t('workflow.monitor.actor'),
          'onUpdate:value': (v: WfId | null) => {
            setValue(v)
            search()
          },
        }),
    },
  },
  {
    key: 'ccUserId',
    title: () => t('workflow.monitor.cc'),
    width: 1,
    hideInTable: true,
    hideInSetting: true,
    search: {
      key: 'ccUserId',
      label: () => t('workflow.monitor.cc'),
      render: ({ value, setValue, search }) =>
        h(UserSelect, {
          source: 'workflow',
          value: value as WfId | null,
          clearable: true,
          placeholder: t('workflow.monitor.cc'),
          'onUpdate:value': (v: WfId | null) => {
            setValue(v)
            search()
          },
        }),
    },
  },
  {
    key: 'businessKey',
    title: () => t('workflow.monitor.businessKey'),
    width: 140,
    ellipsis: { tooltip: true },
    search: { props: { clearable: true } },
    render: (r) => r.businessKey || '—',
  },
  {
    key: 'status',
    title: () => t('common.status'),
    width: 110,
    search: true,
    options: [
      { label: () => t('workflow.status.running'), value: 1 },
      { label: () => t('workflow.status.approved'), value: 2 },
      { label: () => t('workflow.status.rejected'), value: 3 },
      { label: () => t('workflow.status.cancelled'), value: 4 },
      { label: () => t('workflow.status.terminated'), value: 5 },
    ],
    render: (r) =>
      h(NTag, { size: 'small', type: statusType(r), bordered: false }, () => statusLabel(r)),
  },
  { key: 'createTime', title: () => t('workflow.monitor.createTime'), width: 170, format: 'datetime' },
  {
    key: 'op',
    title: () => t('common.operation'),
    width: 150,
    fixed: 'right',
    hideInSetting: true,
    render: (r) => {
      const allowedKinds: WfAdminInterventionKind[] = r.returnedToStarter
        ? ['terminate']
        : ['transfer', 'skip', 'forceReturn', 'terminate']
      const adminOptions = isRunning(r)
        ? allowedKinds
            .filter((kind) => authStore.hasPerm(adminPerm[kind]))
            .map((kind) => ({
              key: kind,
              label: adminActionLabel(kind),
            }))
        : []

      return h(NSpace, { size: 4, wrapItem: false }, () => [
        h(
          NButton,
          {
            size: 'small',
            quaternary: true,
            type: 'primary',
            onClick: (e: MouseEvent) => {
              e.stopPropagation()
              openDetail(r)
            },
          },
          () => t('workflow.monitor.view'),
        ),
        adminOptions.length
          ? h(
              NDropdown,
              {
                trigger: 'click',
                options: adminOptions,
                onSelect: (key: string) => {
                  adminModalRef.value?.open(key as WfAdminInterventionKind, r.id)
                },
              },
              () =>
                h(
                  NButton,
                  {
                    size: 'small',
                    quaternary: true,
                    onClick: (e: MouseEvent) => e.stopPropagation(),
                  },
                  () => t('common.more'),
                ),
            )
          : null,
      ])
    },
  },
]
</script>

<template>
  <ProTable
    ref="tableRef"
    storage-key="workflow-monitor"
    row-key="id"
    :columns="columns"
    :fetcher="wfInstanceApi.monitor"
    @row-click="(row: WfInstanceListItem) => openDetail(row)"
    @error="(e) => message.error(translateError(e))"
  >
    <template #toolbar>
      <n-button
        v-if="authStore.hasPerm('GET:/api/v1/workflow/outbox/page')"
        @click="openOutbox"
      >
        <template #icon><AppIcon icon="ph:warning-circle" :size="16" /></template>
        {{ t('workflow.monitor.outbox') }}
      </n-button>
    </template>
    <template #empty>
      <n-empty :description="t('workflow.monitor.empty')" size="small" />
    </template>
  </ProTable>

  <WfAdminActionModal ref="adminModalRef" @completed="tableRef?.refresh?.()" />

  <n-drawer v-model:show="outboxOpen" :width="520" placement="right">
    <n-drawer-content :title="t('workflow.monitor.outboxTitle')" closable>
      <n-spin :show="outboxLoading">
        <n-list v-if="outboxItems.length" bordered>
          <n-list-item v-for="item in outboxItems" :key="String(item.id)">
            <n-space vertical size="small" style="width: 100%">
              <n-space justify="space-between" align="center" style="width: 100%">
                <n-space size="small" align="center">
                  <n-tag size="small" type="error" :bordered="false">{{ item.messageType || '—' }}</n-tag>
                  <span style="font-size: 12px; color: var(--color-text-secondary)">
                    #{{ item.instanceId }} · {{ t('workflow.monitor.attempts') }} {{ item.attemptCount ?? 0 }}
                  </span>
                </n-space>
                <n-button
                  v-if="authStore.hasPerm('POST:/api/v1/workflow/outbox/{id:long}/replay')"
                  size="tiny"
                  type="primary"
                  secondary
                  :loading="replayingId === String(item.id)"
                  @click="replayOutbox(item)"
                >
                  {{ t('workflow.monitor.outboxReplay') }}
                </n-button>
              </n-space>
              <div v-if="item.lastError" style="font-size: 12px; color: var(--color-danger); word-break: break-all">
                {{ t('workflow.monitor.lastError') }}：{{ item.lastError }}
              </div>
            </n-space>
          </n-list-item>
        </n-list>
        <n-empty v-else :description="t('workflow.monitor.outboxEmpty')" size="small" />
      </n-spin>
    </n-drawer-content>
  </n-drawer>
</template>
