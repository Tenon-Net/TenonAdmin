// 待我审批列表。菜单 component 填 `workflow/todo/index`。
// 「办理」进实例详情(`/workflow/instance/:id/detail`);逾期(dueTime 已过)标警示 Tag。
import { useCallback, useEffect, useMemo, useRef, useState } from 'react'
import { App, Button, Space, Switch, Tag } from 'antd'
import { useTranslation } from 'react-i18next'
import { useNavigate } from 'react-router-dom'
import type { ProColumns } from '@ant-design/pro-components'
import { DataTable, type DataTableHandle, type PageFetcher } from '@/components/DataTable'
import { workflowTodoBus } from '@/composables/useRealtime'
import { useCachedPageActive } from '@/layouts/CachedPageActive'
import { wfMobileShareApi, wfTaskApi } from '@/api'
import { translateError } from '@/utils/error'
import { formatDateTime } from '@/workflow/statusLabels'
import type { WfTodoItem } from '@/types/workflow'

function isOverdue(due: string | null | undefined): boolean {
  if (!due) return false
  const ts = Date.parse(due)
  return Number.isFinite(ts) && ts < Date.now()
}

export default function WfTodoPage() {
  const { t } = useTranslation()
  const { message } = App.useApp()
  const navigate = useNavigate()
  const tableRef = useRef<DataTableHandle>(null)
  const active = useCachedPageActive()
  const wasActiveRef = useRef(active)
  const [mobileHostEnabled, setMobileHostEnabled] = useState(false)
  const [mobileUserEnabled, setMobileUserEnabled] = useState(false)
  const [mobilePrefSaving, setMobilePrefSaving] = useState(false)

  useEffect(() => {
    let alive = true
    void wfMobileShareApi.getPreference()
      .then((pref) => {
        if (!alive) return
        setMobileHostEnabled(Boolean(pref.hostEnabled))
        setMobileUserEnabled(Boolean(pref.userEnabled))
      })
      .catch(() => undefined)
    return () => { alive = false }
  }, [])

  const onToggleMobilePref = useCallback(async (next: boolean) => {
    setMobilePrefSaving(true)
    try {
      const saved = await wfMobileShareApi.setPreference(next)
      setMobileUserEnabled(Boolean(saved.userEnabled))
      message.success(t(saved.userEnabled ? 'workflow.todo.mobileApprovalOn' : 'workflow.todo.mobileApprovalOff'))
    } catch (e) {
      message.error(translateError(e))
    } finally {
      setMobilePrefSaving(false)
    }
  }, [message, t])
  // #53:实时推送新待办/撤回/加减签时自动重拉列表,无需手动刷新。
  useEffect(() => workflowTodoBus.on(() => tableRef.current?.reload()), [])
  useEffect(() => {
    if (active && !wasActiveRef.current) tableRef.current?.reload()
    wasActiveRef.current = active
  }, [active])

  const fetchTodos: PageFetcher<WfTodoItem> = (q) => wfTaskApi.todo({
    page: q.page,
    pageSize: q.pageSize,
    businessKey: typeof q.businessKey === 'string' && q.businessKey.trim() ? q.businessKey.trim() : undefined,
  })

  const openDetail = useCallback(
    (r: WfTodoItem) => {
      if (r.instanceId == null) return
      navigate(`/workflow/instance/${r.instanceId}/detail?from=/workflow/todo`)
    },
    [navigate],
  )

  const columns = useMemo<ProColumns<WfTodoItem>[]>(
    () => [
      { title: t('workflow.todo.definition'), dataIndex: 'definitionName', minWidth: 160, ellipsis: true, search: false },
      {
        title: t('workflow.todo.starter'), dataIndex: 'starterName', width: 120, ellipsis: true, search: false,
        render: (_, r) => r.starterName?.trim() || '—',
      },
      {
        title: t('workflow.todo.summary'), dataIndex: 'summary', minWidth: 200, ellipsis: true, search: false,
        render: (_, r) => r.summary?.trim() || '—',
      },
      {
        title: t('workflow.todo.node'), dataIndex: 'nodeName', width: 140, ellipsis: true, search: false,
        render: (_, r) => r.nodeName || '—',
      },
      {
        title: t('common.status'), key: 'status', width: 96, search: false,
        render: () => <Tag color="processing">{t('workflow.todo.pending')}</Tag>,
      },
      {
        title: t('workflow.todo.businessKey'), dataIndex: 'businessKey', width: 140, ellipsis: true,
        render: (_, r) => r.businessKey || '—',
      },
      {
        title: t('workflow.todo.createTime'), dataIndex: 'createTime', width: 170, search: false,
        render: (_, r) => formatDateTime(r.createTime),
      },
      {
        title: t('workflow.todo.dueTime'), dataIndex: 'dueTime', width: 170, search: false,
        render: (_, r) => {
          if (!r.dueTime) return '—'
          const text = formatDateTime(r.dueTime)
          return isOverdue(r.dueTime) ? <Tag color="warning">{`${t('workflow.todo.overdue')} ${text}`}</Tag> : text
        },
      },
      {
        title: t('common.operation'), key: 'op', search: false, hideInSetting: true, width: 100, fixed: 'right',
        render: (_, r) => (
          <Space size={0}>
            <Button type="link" size="small" onClick={(e) => { e.stopPropagation(); openDetail(r) }}>
              {t('workflow.todo.handle')}
            </Button>
          </Space>
        ),
      },
    ],
    [t, openDetail],
  )

  return (
    <DataTable<WfTodoItem>
      columns={columns}
      fetcher={fetchTodos}
      persistKey="workflow-todo"
      ref={tableRef}
      rowKey="taskId"
      onRowClick={openDetail}
      toolbar={
        mobileHostEnabled ? (
          <Space size={8}>
            <span style={{ fontSize: 'var(--font-size-sm)', color: 'var(--color-text-secondary)' }}>
              {t('workflow.todo.mobileApproval')}
            </span>
            <Switch
              size="small"
              checked={mobileUserEnabled}
              loading={mobilePrefSaving}
              onChange={(checked) => void onToggleMobilePref(checked)}
            />
          </Space>
        ) : undefined
      }
    />
  )
}
