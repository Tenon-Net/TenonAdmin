<script setup lang="ts">
/**
 * 抄送我的。菜单 component 填 `workflow/cc/index`。
 * 行点「查看」进实例详情;详情 GET 会把该用户本实例未读行标已读。
 */
import { h, onActivated, shallowRef, useTemplateRef } from 'vue'
import { useRouter } from 'vue-router'
import { NButton, NEmpty, NSpace, NTag, useMessage } from 'naive-ui'
import { useI18n } from 'vue-i18n'
import { ProTable, type ProTableColumn, type ProTableInst } from 'tenon-naive-pro-table'
import { wfCcApi } from '@/api'
import { translateError } from '@/utils/error'
import { normalizeWfId } from '@/workflow/id'
import type { WfCcItem } from '@/types/workflow'

const { t } = useI18n()
const router = useRouter()
const message = useMessage()
const tableRef = useTemplateRef<ProTableInst<WfCcItem>>('tableRef')

function openDetail(r: WfCcItem) {
  if (r.instanceId == null) return
  void router.push({
    path: `/workflow/instance/${r.instanceId}/detail`,
    query: { from: '/workflow/cc' },
  })
}

async function markRead(r: WfCcItem) {
  const id = normalizeWfId(r.id)
  if (id == null) return
  try {
    await wfCcApi.read(id)
    await tableRef.value?.refresh()
  } catch (e) {
    message.error(translateError(e))
  }
}

// 打开详情会标已读,但本页被 keep-alive。回到本页时重拉已读状态和总数。
const skipRefresh = shallowRef(true)
onActivated(() => {
  if (skipRefresh.value) {
    skipRefresh.value = false
    return
  }
  void tableRef.value?.refresh()
})

const columns: ProTableColumn<WfCcItem>[] = [
  { key: 'definitionName', title: () => t('workflow.cc.definition'), minWidth: 160, ellipsis: { tooltip: true } },
  {
    key: 'starterName',
    title: () => t('workflow.cc.starter'),
    width: 120,
    ellipsis: { tooltip: true },
    render: (r) => r.starterName?.trim() || '—',
  },
  {
    key: 'summary',
    title: () => t('workflow.cc.summary'),
    minWidth: 200,
    ellipsis: { tooltip: true },
    render: (r) => r.summary?.trim() || '—',
  },
  {
    key: 'nodeName',
    title: () => t('workflow.cc.node'),
    width: 140,
    ellipsis: { tooltip: true },
    render: (r) => r.nodeName || '—',
  },
  {
    key: 'isRead',
    title: () => t('workflow.cc.readState'),
    width: 96,
    search: {
      key: 'onlyUnread',
      label: () => t('workflow.cc.readState'),
    },
    options: [
      { label: () => t('workflow.cc.onlyUnread'), value: true },
    ],
    render: (r) =>
      h(
        NTag,
        { size: 'small', type: r.isRead ? 'default' : 'info', bordered: false },
        () => (r.isRead ? t('workflow.cc.read') : t('workflow.cc.unread')),
      ),
  },
  {
    key: 'businessKey',
    title: () => t('workflow.cc.businessKey'),
    width: 140,
    ellipsis: { tooltip: true },
    search: { props: { clearable: true } },
    render: (r) => r.businessKey || '—',
  },
  { key: 'createTime', title: () => t('workflow.cc.createTime'), width: 170, format: 'datetime' },
  {
    key: 'op',
    title: () => t('common.operation'),
    width: 140,
    fixed: 'right',
    hideInSetting: true,
    render: (r) =>
      h(NSpace, { size: 4, wrapItem: false }, () => [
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
          () => t('workflow.cc.view'),
        ),
        !r.isRead
          ? h(
              NButton,
              {
                size: 'small',
                quaternary: true,
                onClick: (e: MouseEvent) => {
                  e.stopPropagation()
                  void markRead(r)
                },
              },
              () => t('workflow.cc.markRead'),
            )
          : null,
      ]),
  },
]
</script>

<template>
  <ProTable
    ref="tableRef"
    storage-key="workflow-cc"
    row-key="id"
    :columns="columns"
    :fetcher="wfCcApi.page"
    @row-click="(row: WfCcItem) => openDetail(row)"
    @error="(e) => message.error(translateError(e))"
  >
    <template #empty>
      <n-empty :description="t('workflow.cc.empty')" size="small" />
    </template>
  </ProTable>
</template>
