// 抄送我的。菜单 component 填 `workflow/cc/index`。
// 「查看」进实例详情;详情 GET 会把该用户本实例的未读行标已读。
import { useCallback, useEffect, useMemo, useRef } from 'react'
import { App, Button, Space, Tag } from 'antd'
import { useTranslation } from 'react-i18next'
import { useNavigate } from 'react-router-dom'
import type { ProColumns } from '@ant-design/pro-components'
import { DataTable, type DataTableHandle, type PageFetcher } from '@/components/DataTable'
import { useCachedPageActive } from '@/layouts/CachedPageActive'
import { wfCcApi } from '@/api'
import { translateError } from '@/utils/error'
import { formatDateTime } from '@/workflow/statusLabels'
import { normalizeWfId } from '@/workflow/id'
import type { WfCcItem } from '@/types/workflow'

export default function WfCcPage() {
  const { t } = useTranslation()
  const { message } = App.useApp()
  const navigate = useNavigate()
  const tableRef = useRef<DataTableHandle>(null)
  const active = useCachedPageActive()
  const wasActiveRef = useRef(active)
  useEffect(() => {
    if (active && !wasActiveRef.current) tableRef.current?.reload()
    wasActiveRef.current = active
  }, [active])

  const fetchCc: PageFetcher<WfCcItem> = (q) => wfCcApi.page({
    page: q.page,
    pageSize: q.pageSize,
    onlyUnread: q.isRead === 'unread' ? true : undefined,
    businessKey: typeof q.businessKey === 'string' && q.businessKey.trim() ? q.businessKey.trim() : undefined,
  })

  const openDetail = useCallback(
    (r: WfCcItem) => {
      if (r.instanceId == null) return
      navigate(`/workflow/instance/${r.instanceId}/detail?from=/workflow/cc`)
    },
    [navigate],
  )

  const markRead = useCallback(async (r: WfCcItem) => {
    const id = normalizeWfId(r.id)
    if (id === null) return
    try {
      await wfCcApi.read(id)
      tableRef.current?.reload()
    } catch (e) {
      message.error(translateError(e))
    }
  }, [message])

  const columns = useMemo<ProColumns<WfCcItem>[]>(
    () => [
      { title: t('workflow.cc.definition'), dataIndex: 'definitionName', minWidth: 160, ellipsis: true, search: false },
      {
        title: t('workflow.cc.starter'), dataIndex: 'starterName', width: 120, ellipsis: true, search: false,
        render: (_, r) => r.starterName?.trim() || '—',
      },
      {
        title: t('workflow.cc.summary'), dataIndex: 'summary', minWidth: 200, ellipsis: true, search: false,
        render: (_, r) => r.summary?.trim() || '—',
      },
      {
        title: t('workflow.cc.node'), dataIndex: 'nodeName', width: 140, ellipsis: true, search: false,
        render: (_, r) => r.nodeName || '—',
      },
      {
        title: t('workflow.cc.readState'), dataIndex: 'isRead', width: 96, valueType: 'select',
        fieldProps: {
          allowClear: true,
          options: [{ label: t('workflow.cc.onlyUnread'), value: 'unread' }],
        },
        render: (_, r) => (
          <Tag color={r.isRead ? 'default' : 'processing'}>{t(r.isRead ? 'workflow.cc.read' : 'workflow.cc.unread')}</Tag>
        ),
      },
      {
        title: t('workflow.cc.businessKey'), dataIndex: 'businessKey', width: 140, ellipsis: true,
        render: (_, r) => r.businessKey || '—',
      },
      {
        title: t('workflow.cc.createTime'), dataIndex: 'createTime', width: 170, search: false,
        render: (_, r) => formatDateTime(r.createTime),
      },
      {
        title: t('common.operation'), key: 'op', search: false, hideInSetting: true, width: 140, fixed: 'right',
        render: (_, r) => (
          <Space size={0}>
            <Button type="link" size="small" onClick={(e) => { e.stopPropagation(); openDetail(r) }}>
              {t('workflow.cc.view')}
            </Button>
            {!r.isRead ? (
              <Button type="link" size="small" onClick={(e) => { e.stopPropagation(); void markRead(r) }}>
                {t('workflow.cc.markRead')}
              </Button>
            ) : null}
          </Space>
        ),
      },
    ],
    [t, openDetail, markRead],
  )

  return (
    <DataTable<WfCcItem>
      ref={tableRef}
      columns={columns}
      fetcher={fetchCc}
      persistKey="workflow-cc"
      rowKey="id"
      onRowClick={openDetail}
    />
  )
}
