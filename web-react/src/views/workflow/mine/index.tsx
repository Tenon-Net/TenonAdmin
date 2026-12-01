// 我发起的。菜单 component 填 `workflow/mine/index`。
// 行点击或「查看」进实例详情。
import { useCallback, useEffect, useMemo, useRef } from 'react'
import { Button, Space, Tag } from 'antd'
import { useTranslation } from 'react-i18next'
import { useNavigate } from 'react-router-dom'
import type { ProColumns } from '@ant-design/pro-components'
import { DataTable, type DataTableHandle, type PageFetcher } from '@/components/DataTable'
import { useCachedPageActive } from '@/layouts/CachedPageActive'
import { wfInstanceApi } from '@/api'
import { formatDateTime, instanceStatusColor, normalizeInstanceStatus } from '@/workflow/statusLabels'
import { runtimeStatusKey } from '@/workflow/runtimeStatus'
import type { WfInstanceListItem, WfInstanceStatus } from '@/types/workflow'

export default function WfMinePage() {
  const { t } = useTranslation()
  const navigate = useNavigate()
  const tableRef = useRef<DataTableHandle>(null)
  const active = useCachedPageActive()
  const wasActiveRef = useRef(active)
  useEffect(() => {
    if (active && !wasActiveRef.current) tableRef.current?.reload()
    wasActiveRef.current = active
  }, [active])

  const fetchMine: PageFetcher<WfInstanceListItem> = (q) => wfInstanceApi.page({
    page: q.page,
    pageSize: q.pageSize,
    businessKey: typeof q.businessKey === 'string' && q.businessKey.trim() ? q.businessKey.trim() : undefined,
    status: typeof q.status === 'number' ? (q.status as WfInstanceStatus) : undefined,
  })

  const openDetail = useCallback(
    (r: WfInstanceListItem) => {
      if (r.id == null) return
      navigate(`/workflow/instance/${r.id}/detail?from=/workflow/mine`)
    },
    [navigate],
  )

  const columns = useMemo<ProColumns<WfInstanceListItem>[]>(
    () => [
      { title: t('workflow.mine.definition'), dataIndex: 'definitionName', minWidth: 160, ellipsis: true, search: false },
      {
        title: t('workflow.mine.starter'), dataIndex: 'starterName', width: 120, ellipsis: true, search: false,
        render: (_, r) => r.starterName?.trim() || '—',
      },
      {
        title: t('workflow.mine.summary'), dataIndex: 'summary', minWidth: 200, ellipsis: true, search: false,
        render: (_, r) => r.summary?.trim() || '—',
      },
      {
        title: t('workflow.mine.currentNode'), dataIndex: 'currentNodeSummary', minWidth: 160, ellipsis: true, search: false,
        render: (_, r) => r.currentNodeSummary?.trim() || '—',
      },
      {
        title: t('workflow.mine.version'), dataIndex: 'version', width: 80, align: 'center', search: false,
        render: (_, r) => (r.version == null ? '—' : `v${r.version}`),
      },
      {
        title: t('workflow.mine.businessKey'), dataIndex: 'businessKey', width: 140, ellipsis: true,
        render: (_, r) => r.businessKey || '—',
      },
      {
        title: t('common.status'), dataIndex: 'status', width: 120, valueType: 'select',
        fieldProps: {
          allowClear: true,
          options: [
            { label: t('workflow.status.running'), value: 1 },
            { label: t('workflow.status.approved'), value: 2 },
            { label: t('workflow.status.rejected'), value: 3 },
            { label: t('workflow.status.cancelled'), value: 4 },
            { label: t('workflow.status.terminated'), value: 5 },
          ],
        },
        render: (_, r) => (
          <Tag color={runtimeStatusKey(r) ? 'gold' : instanceStatusColor(r.status)}>
            {t(`workflow.status.${runtimeStatusKey(r) ?? normalizeInstanceStatus(r.status)}`)}
          </Tag>
        ),
      },
      {
        title: t('workflow.mine.createTime'), dataIndex: 'createTime', width: 170, search: false,
        render: (_, r) => formatDateTime(r.createTime),
      },
      {
        title: t('common.operation'), key: 'op', search: false, hideInSetting: true, width: 100, fixed: 'right',
        render: (_, r) => (
          <Space size={0}>
            <Button type="link" size="small" onClick={(e) => { e.stopPropagation(); openDetail(r) }}>
              {t('workflow.mine.view')}
            </Button>
          </Space>
        ),
      },
    ],
    [t, openDetail],
  )

  return (
    <DataTable<WfInstanceListItem>
      ref={tableRef}
      columns={columns}
      fetcher={fetchMine}
      persistKey="workflow-mine"
      rowKey="id"
      onRowClick={openDetail}
    />
  )
}
