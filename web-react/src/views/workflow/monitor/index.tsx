// 流程监控。菜单 component 填 `workflow/monitor/index`。
// 参与筛选(发起人/办理人/抄送人)是业务过滤,不是数据权限;行点击进同一实例详情。
// 运行中的实例通过「更多」收拢强制转办、跳过节点与终止;工具栏提供外发死信查看与重放。
import { useCallback, useEffect, useMemo, useRef, useState } from 'react'
import { App, Button, Drawer, Dropdown, Empty, Popconfirm, Space, Spin, Tag, Typography } from 'antd'
import { useTranslation } from 'react-i18next'
import { useNavigate } from 'react-router-dom'
import type { ProColumns } from '@ant-design/pro-components'
import { AppIcon } from '@/components/AppIcon'
import { Can } from '@/components/Can'
import { DataTable, type DataTableHandle, type PageFetcher } from '@/components/DataTable'
import { UserSelect } from '@/components/UserSelect'
import { useCachedPageActive } from '@/layouts/CachedPageActive'
import { wfInstanceApi, wfMobileShareApi, wfOutboxApi } from '@/api'
import { useHasPerm } from '@/stores/auth'
import { normalizeWfId, wfInstanceDetailPath } from '@/workflow/id'
import { formatDateTime, instanceStatusColor, normalizeInstanceStatus } from '@/workflow/statusLabels'
import { runtimeStatusKey } from '@/workflow/runtimeStatus'
import { translateError } from '@/utils/error'
import type { WfInstanceListItem, WfMobileShareItem, WfOutboxItem } from '@/types/workflow'
import {
  WfAdminActionModal,
  type WfAdminActionModalHandle,
  type WfAdminInterventionKind,
} from './WfAdminActionModal'

/** 实例状态 1–5(与 statusLabels 的数字表同源)。 */
const STATUS_VALUES = [1, 2, 3, 4, 5] as const
const ADMIN_PERM: Record<WfAdminInterventionKind, string> = {
  transfer: 'POST:/api/v1/workflow/instance/force-transfer',
  terminate: 'POST:/api/v1/workflow/instance/terminate',
  skip: 'POST:/api/v1/workflow/instance/skip',
  forceReturn: 'POST:/api/v1/workflow/instance/force-return',
}

export default function WfMonitorPage() {
  const { t } = useTranslation()
  const navigate = useNavigate()
  const { message } = App.useApp()
  const has = useHasPerm()
  const tableRef = useRef<DataTableHandle>(null)
  const adminModalRef = useRef<WfAdminActionModalHandle>(null)

  const active = useCachedPageActive()
  const wasActiveRef = useRef(active)
  useEffect(() => {
    if (active && !wasActiveRef.current) tableRef.current?.reload()
    wasActiveRef.current = active
  }, [active])

  const [outboxOpen, setOutboxOpen] = useState(false)
  const [outboxLoading, setOutboxLoading] = useState(false)
  const [replayingId, setReplayingId] = useState<string | null>(null)
  const [outboxItems, setOutboxItems] = useState<WfOutboxItem[]>([])

  const [sharesOpen, setSharesOpen] = useState(false)
  const [sharesLoading, setSharesLoading] = useState(false)
  const [revokingId, setRevokingId] = useState<string | null>(null)
  const [shareItems, setShareItems] = useState<WfMobileShareItem[]>([])

  const loadShares = useCallback(async () => {
    setSharesLoading(true)
    try {
      const res = await wfMobileShareApi.page({ page: 1, pageSize: 50 })
      setShareItems(res.items ?? [])
    } catch (e) {
      message.error(translateError(e))
    } finally {
      setSharesLoading(false)
    }
  }, [message])

  const openShares = useCallback(() => {
    setSharesOpen(true)
    void loadShares()
  }, [loadShares])

  const revokeShare = useCallback(async (item: WfMobileShareItem) => {
    const id = normalizeWfId(item.id)
    if (id == null) return
    setRevokingId(String(id))
    try {
      await wfMobileShareApi.revoke(id)
      message.success(t('workflow.monitor.mobileShareRevoked'))
      await loadShares()
    } catch (e) {
      message.error(translateError(e))
    } finally {
      setRevokingId(null)
    }
  }, [loadShares, message, t])

  const shareStatusMeta = (status: number | undefined): { key: string; color: string } => {
    switch (Number(status)) {
      case 1: return { key: 'active', color: 'success' }
      case 2: return { key: 'locked', color: 'warning' }
      case 3: return { key: 'revoked', color: 'error' }
      default: return { key: 'superseded', color: 'default' }
    }
  }

  const loadOutbox = useCallback(async () => {
    setOutboxLoading(true)
    try {
      const res = await wfOutboxApi.page({ page: 1, pageSize: 50, status: 3 })
      setOutboxItems(res.items ?? [])
    } catch (e) {
      message.error(translateError(e))
    } finally {
      setOutboxLoading(false)
    }
  }, [message])

  const openOutbox = useCallback(() => {
    setOutboxOpen(true)
    void loadOutbox()
  }, [loadOutbox])

  const replayOutbox = useCallback(async (item: WfOutboxItem) => {
    const id = normalizeWfId(item.id)
    if (id == null) return
    setReplayingId(String(id))
    try {
      await wfOutboxApi.replay(id)
      message.success(t('common.success'))
      await loadOutbox()
    } catch (e) {
      message.error(translateError(e))
    } finally {
      setReplayingId(null)
    }
  }, [loadOutbox, message, t])

  const fetchMonitor: PageFetcher<WfInstanceListItem> = (q) =>
    wfInstanceApi.monitor({
      page: q.page,
      pageSize: q.pageSize,
      status: typeof q.status === 'number' ? q.status : undefined,
      businessKey: typeof q.businessKey === 'string' ? q.businessKey : undefined,
      starterUserId: normalizeWfId(q.starterUserId) ?? undefined,
      actorUserId: normalizeWfId(q.actorUserId) ?? undefined,
      ccUserId: normalizeWfId(q.ccUserId) ?? undefined,
    })

  const openDetail = useCallback(
    (r: WfInstanceListItem) => {
      if (r.id == null) return
      const path = wfInstanceDetailPath(r.id)
      if (path == null) {
        message.warning(t('workflow.monitor.unsafeId'))
        return
      }
      navigate(path)
    },
    [message, navigate, t],
  )

  const columns = useMemo<ProColumns<WfInstanceListItem>[]>(
    () => [
      { title: t('workflow.monitor.definition'), dataIndex: 'definitionName', minWidth: 160, ellipsis: true, search: false },
      {
        title: t('workflow.monitor.version'), dataIndex: 'version', width: 80, align: 'center', search: false,
        render: (_, r) => (r.version == null ? '—' : `v${r.version}`),
      },
      {
        title: t('workflow.monitor.starter'), dataIndex: 'starterUserId', width: 140,
        formItemRender: () => <UserSelect source="workflow" placeholder={t('workflow.monitor.starter')} />,
        render: (_, r) => r.starterName?.trim() || '—',
      },
      {
        title: t('workflow.monitor.currentNode'), dataIndex: 'currentNodeSummary', minWidth: 170, ellipsis: true, search: false,
        render: (_, r) => r.currentNodeSummary?.trim() || '—',
      },
      {
        title: t('workflow.monitor.actor'), dataIndex: 'actorUserId', hideInTable: true, hideInSetting: true,
        formItemRender: () => <UserSelect source="workflow" placeholder={t('workflow.monitor.actor')} />,
      },
      {
        title: t('workflow.monitor.cc'), dataIndex: 'ccUserId', hideInTable: true, hideInSetting: true,
        formItemRender: () => <UserSelect source="workflow" placeholder={t('workflow.monitor.cc')} />,
      },
      {
        title: t('workflow.monitor.businessKey'), dataIndex: 'businessKey', width: 140, ellipsis: true,
        render: (_, r) => r.businessKey || '—',
      },
      {
        title: t('common.status'), dataIndex: 'status', width: 110, valueType: 'select',
        fieldProps: {
          allowClear: true,
          options: STATUS_VALUES.map((v) => ({ label: t(`workflow.status.${normalizeInstanceStatus(v)}`), value: v })),
        },
        render: (_, r) => (
          <Tag color={runtimeStatusKey(r) ? 'gold' : instanceStatusColor(r.status)}>
            {t(`workflow.status.${runtimeStatusKey(r) ?? normalizeInstanceStatus(r.status)}`)}
          </Tag>
        ),
      },
      {
        title: t('workflow.monitor.createTime'), dataIndex: 'createTime', width: 170, search: false,
        render: (_, r) => formatDateTime(r.createTime),
      },
      {
        title: t('common.operation'), key: 'op', search: false, hideInSetting: true, width: 150, fixed: 'right',
        render: (_, r) => {
          const allowedKinds: WfAdminInterventionKind[] = r.returnedToStarter
            ? ['terminate']
            : ['transfer', 'skip', 'forceReturn', 'terminate']
          const items = Number(r.status) === 1
            ? allowedKinds
                .filter((item) => has(ADMIN_PERM[item]))
                .map((item) => ({
                  key: item,
                  label: t(`workflow.monitor.${item === 'transfer' ? 'forceTransfer' : item}`),
                  danger: item === 'terminate',
                }))
            : []

          return (
            <Space size={0}>
              <Button type="link" size="small" onClick={(e) => { e.stopPropagation(); openDetail(r) }}>
                {t('workflow.monitor.view')}
              </Button>
              {items.length > 0 ? (
                <Dropdown
                  trigger={['click']}
                  menu={{
                    items,
                    onClick: ({ key, domEvent }) => {
                      domEvent.stopPropagation()
                      adminModalRef.current?.open(key as WfAdminInterventionKind, r.id)
                    },
                  }}
                >
                  <Button type="link" size="small" onClick={(e) => e.stopPropagation()}>
                    {t('common.more')}
                  </Button>
                </Dropdown>
              ) : null}
            </Space>
          )
        },
      },
    ],
    [t, openDetail, has],
  )

  return (
    <>
      <DataTable<WfInstanceListItem>
        ref={tableRef}
        columns={columns}
        fetcher={fetchMonitor}
        persistKey="workflow-monitor"
        rowKey="id"
        onRowClick={openDetail}
        toolbar={
          <Space size={8}>
            <Can code="GET:/api/v1/workflow/mobile-share/page">
              <Button icon={<AppIcon icon="ph:link-simple" size={16} />} onClick={openShares}>
                {t('workflow.monitor.mobileShares')}
              </Button>
            </Can>
            <Can code="GET:/api/v1/workflow/outbox/page">
              <Button icon={<AppIcon icon="ph:warning-circle" size={16} />} onClick={openOutbox}>
                {t('workflow.monitor.outbox')}
              </Button>
            </Can>
          </Space>
        }
      />

      <WfAdminActionModal ref={adminModalRef} onCompleted={() => tableRef.current?.reload()} />

      <Drawer
        open={outboxOpen}
        title={t('workflow.monitor.outboxTitle')}
        width={520}
        onClose={() => setOutboxOpen(false)}
      >
        <Spin spinning={outboxLoading}>
          {outboxItems.length > 0 ? (
            <Space orientation="vertical" size={8} style={{ width: '100%' }}>
              {outboxItems.map((item) => (
                <div
                  key={String(item.id)}
                  style={{
                    padding: '10px 12px',
                    border: '1px solid var(--color-border)',
                    borderRadius: 6,
                  }}
                >
                  <Space orientation="vertical" size={4} style={{ width: '100%' }}>
                    <Space style={{ width: '100%', justifyContent: 'space-between' }}>
                      <Space size={6}>
                        <Tag color="error">{item.messageType || '—'}</Tag>
                        <Typography.Text type="secondary" style={{ fontSize: 'var(--font-size-xs)' }}>
                          #{item.instanceId} · {t('workflow.monitor.attempts')} {item.attemptCount ?? 0}
                        </Typography.Text>
                      </Space>
                      {has('POST:/api/v1/workflow/outbox/{id:long}/replay') ? (
                        <Button
                          size="small"
                          type="link"
                          loading={replayingId === String(item.id)}
                          onClick={() => void replayOutbox(item)}
                        >
                          {t('workflow.monitor.outboxReplay')}
                        </Button>
                      ) : null}
                    </Space>
                    {item.lastError ? (
                      <Typography.Text type="danger" style={{ fontSize: 'var(--font-size-xs)', wordBreak: 'break-all' }}>
                        {t('workflow.monitor.lastError')}：{item.lastError}
                      </Typography.Text>
                    ) : null}
                  </Space>
                </div>
              ))}
            </Space>
          ) : (
            <Empty description={t('workflow.monitor.outboxEmpty')} />
          )}
        </Spin>
      </Drawer>

      <Drawer
        open={sharesOpen}
        title={t('workflow.monitor.mobileSharesTitle')}
        size={560}
        onClose={() => setSharesOpen(false)}
      >
        <Spin spinning={sharesLoading}>
          {shareItems.length > 0 ? (
            <Space orientation="vertical" size={8} style={{ width: '100%' }}>
              {shareItems.map((item) => {
                const meta = shareStatusMeta(item.status)
                return (
                  <div
                    key={String(item.id)}
                    style={{
                      padding: '10px 12px',
                      border: '1px solid var(--color-border)',
                      borderRadius: 6,
                    }}
                  >
                    <Space orientation="vertical" size={4} style={{ width: '100%' }}>
                      <Space style={{ width: '100%', justifyContent: 'space-between' }} wrap>
                        <Space size={6} wrap>
                          <Tag color={meta.color}>{t(`workflow.monitor.mobileShareStatus.${meta.key}`)}</Tag>
                          <Typography.Text strong>{item.definitionName || '—'}</Typography.Text>
                          {item.businessKey ? (
                            <Typography.Text type="secondary">· {item.businessKey}</Typography.Text>
                          ) : null}
                        </Space>
                        {Number(item.status) === 1 && has('POST:/api/v1/workflow/mobile-share/revoke') ? (
                          <Popconfirm
                            title={t('workflow.monitor.mobileShareRevokeConfirm')}
                            onConfirm={() => void revokeShare(item)}
                          >
                            <Button size="small" danger type="link" loading={revokingId === String(item.id)}>
                              {t('workflow.monitor.mobileShareRevoke')}
                            </Button>
                          </Popconfirm>
                        ) : null}
                      </Space>
                      <Space size={12} wrap style={{ fontSize: 'var(--font-size-xs)', color: 'var(--color-text-secondary)' }}>
                        <span>{item.nodeName || item.nodeId || '—'}</span>
                        <span>{item.assigneeName || '—'}</span>
                        <span>{t('workflow.monitor.mobileShareExpires')}：{formatDateTime(item.expiresAtUtc)}</span>
                        {item.consumedAtUtc ? (
                          <span>{t('workflow.monitor.mobileShareUsed')}：{formatDateTime(item.consumedAtUtc)}</span>
                        ) : null}
                      </Space>
                    </Space>
                  </div>
                )
              })}
            </Space>
          ) : (
            <Empty description={t('workflow.monitor.mobileSharesEmpty')} />
          )}
        </Spin>
      </Drawer>
    </>
  )
}
