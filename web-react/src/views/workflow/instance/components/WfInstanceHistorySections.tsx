import { Card, Collapse, Empty, List, Space, Tag, Timeline, Typography } from 'antd'
import { useTranslation } from 'react-i18next'
import type { WfHistoryItem, WfHisTask, WfParallelArm, WfParallelFork } from '@/types/workflow'
import { findNode } from '@/workflow/model'
import type { WfModel } from '@/workflow/schema'
import { formatDateTime, normalizeTaskAction, taskActionColor } from '@/workflow/statusLabels'

/** 并行分叉状态 1 等待汇合 / 2 已汇合 / 3 已取消。 */
const FORK_STATUS: Record<number, { color: string; key: string }> = {
  1: { color: 'processing', key: 'waiting' },
  2: { color: 'success', key: 'joined' },
  3: { color: 'warning', key: 'cancelled' },
}

/** 并行臂状态 1 进行中 / 2 已完成 / 3 已取消。 */
const ARM_STATUS: Record<number, { color: string; key: string }> = {
  1: { color: 'processing', key: 'active' },
  2: { color: 'success', key: 'completed' },
  3: { color: 'warning', key: 'cancelled' },
}

/** Tag 语义色 → Timeline 节点色(Timeline 只认自己那套色名)。 */
const TIMELINE_COLOR: Record<string, string> = {
  success: 'green',
  error: 'red',
  warning: 'orange',
  processing: 'blue',
}

/** 事件流 eventType → 文案键(与 Vue detail 同一张表)。 */
const HISTORY_EVENT: Record<number, string> = {
  1: 'instanceStarted',
  2: 'instanceCompleted',
  3: 'nodeEnter',
  4: 'nodeLeave',
  5: 'gatewayTaken',
  6: 'timeoutFired',
  7: 'taskCreated',
  8: 'taskCompleted',
  9: 'ccSent',
  10: 'taskUrged',
  11: 'duplicateApproverSkipped',
  12: 'resubmitted',
  13: 'rejectRouted',
  14: 'taskReturned',
  15: 'signChanged',
  16: 'takeBack',
  17: 'parallelFork',
  18: 'parallelArmCompleted',
  19: 'parallelJoined',
  20: 'parallelCancelled',
  21: 'nobodyHandled',
  22: 'adminForceTransferred',
  23: 'adminSkipped',
  24: 'mobileShareDecision',
}

/** 流程实例详情中的并行分支状态卡片。 */
export function WfParallelForksCard({ forks, model }: { forks: WfParallelFork[]; model?: WfModel | null }) {
  const { t } = useTranslation()
  if (forks.length === 0) return null

  const armLabel = (fork: WfParallelFork, arm: WfParallelArm): string => {
    const projected = arm.armName?.trim()
    if (projected) return projected
    if (model && fork.nodeId) {
      const modelName = findNode(model.root, fork.nodeId)
        ?.parallelArms?.find((item) => item.id === arm.armId)
        ?.name?.trim()
      if (modelName) return modelName
    }
    return arm.armId || ''
  }

  return (
    <Card size="small" title={t('workflow.detail.parallel.title')}>
      <Space orientation="vertical" size={12} style={{ width: '100%' }}>
        {forks.map((fork) => {
          const forkStatus = FORK_STATUS[Number(fork.status)]
          return (
            <div key={String(fork.forkId)}>
              <Space size={8} wrap>
                <strong>{fork.nodeName || fork.nodeId || `#${fork.forkId}`}</strong>
                <Tag color={forkStatus?.color ?? 'default'}>
                  {t(`workflow.detail.parallel.${forkStatus?.key ?? 'unknown'}`)}
                </Tag>
                <Typography.Text type="secondary">
                  {t('workflow.detail.parallel.join', { count: fork.pendingArmCount ?? 0 })}
                </Typography.Text>
              </Space>
              <List
                size="small"
                dataSource={fork.arms ?? []}
                rowKey={(arm) => `${fork.forkId}-${arm.armId}`}
                renderItem={(arm) => {
                  const armStatus = ARM_STATUS[Number(arm.status)]
                  return (
                    <List.Item>
                      <Space size={8} wrap>
                        <span>{armLabel(fork, arm)}</span>
                        <Tag color={armStatus?.color ?? 'default'}>
                          {t(`workflow.detail.parallel.${armStatus?.key ?? 'unknown'}`)}
                        </Tag>
                        <Typography.Text type="secondary">
                          {arm.currentNodeId
                            ? (arm.currentNodeName || arm.currentNodeId)
                            : t('workflow.detail.parallel.emptyArm')}
                        </Typography.Text>
                        {arm.reason ? <Typography.Text type="secondary">{arm.reason}</Typography.Text> : null}
                      </Space>
                    </List.Item>
                  )
                }}
              />
            </div>
          )
        })}
      </Space>
    </Card>
  )
}

/** 流程实例详情中的审批记录时间线卡片。 */
export function WfInstanceTimelineCard({
  hisTasks,
  resolveNodeTitle,
}: {
  hisTasks: WfHisTask[]
  resolveNodeTitle: (nodeId?: string | null, nodeName?: string | null) => string
}) {
  const { t, i18n } = useTranslation()

  const userFallback = (userId: number | string | null | undefined) =>
    userId == null || userId === '' ? '' : t('workflow.detail.userFallback', { id: userId })
  const operatorName = (name: string | null | undefined, userId: number | string | null | undefined) =>
    name?.trim() || (Number(userId) > 0 ? userFallback(userId) : t('workflow.detail.approvalProgress.system'))
  const nobodySummary = (item: WfHisTask) => {
    const [action, reason] = String(item.comment ?? '').split('|')
    const node = item.nodeName || item.nodeId || ''
    const reasonKey = `workflow.detail.nobody.reason.${reason}`
    const reasonText = reason && i18n.exists(reasonKey) ? t(reasonKey) : t('workflow.detail.nobody.reason.noResolvedUsers')
    const target = item.transferToUserName || (item.transferToUserId != null ? userFallback(item.transferToUserId) : '') || t('workflow.detail.approvalProgress.system')
    const actionText = action === 'autoPass'
      ? t('workflow.detail.nobody.action.autoPass')
      : action === 'transfer'
        ? t('workflow.detail.nobody.action.transfer', { name: target })
        : t('workflow.detail.nobody.action.block')
    return t('workflow.detail.nobody.summary', { node, reason: reasonText, action: actionText })
  }

  return (
    <Card size="small" title={t('workflow.detail.timeline')}>
      {hisTasks.length > 0 ? (
        <Timeline
          items={hisTasks.map((item) => ({
            color: TIMELINE_COLOR[taskActionColor(item.action)] ?? 'gray',
            content: (
              <Space orientation="vertical" size={4}>
                <Space size={8} wrap>
                  <strong>{resolveNodeTitle(item.nodeId, item.nodeName)}</strong>
                  <Typography.Text type="secondary">
                    {item.isAutomatic
                      ? t('workflow.detail.approvalProgress.automatic')
                      : operatorName(item.operatorName, item.userId)}
                  </Typography.Text>
                  {item.isAutomatic && Number(item.userId) > 0 ? (
                    <Typography.Text type="secondary">
                      {t('workflow.detail.approvalProgress.onBehalfOf', { name: operatorName(item.operatorName, item.userId) })}
                    </Typography.Text>
                  ) : null}
                  <Tag color={taskActionColor(item.action)}>
                    {t(`workflow.action.${normalizeTaskAction(item.action)}`)}
                  </Tag>
                  <Typography.Text type="secondary">{formatDateTime(item.createTime)}</Typography.Text>
                </Space>
                {Number(item.action) === 11 ? (
                  <Typography.Text>{nobodySummary(item)}</Typography.Text>
                ) : item.comment ? <Typography.Text>{item.comment}</Typography.Text> : null}
                {Number(item.action) !== 11 && item.transferToUserId != null ? (
                  <Typography.Text type="secondary">
                    {t('workflow.detail.transferTo', { name: item.transferToUserName || userFallback(item.transferToUserId) })}
                  </Typography.Text>
                ) : null}
                {item.targetUserId != null ? (
                  <Typography.Text type="secondary">
                    {t('workflow.detail.signTarget', { name: item.targetUserName || userFallback(item.targetUserId) })}
                  </Typography.Text>
                ) : null}
              </Space>
            ),
          }))}
        />
      ) : (
        <Empty description={t('workflow.detail.noHistory')} />
      )}
    </Card>
  )
}

/** 流程实例详情中的引擎事件流折叠面板。 */
export function WfEventTimelineCard({
  history,
  resolveNodeTitle,
}: {
  history: WfHistoryItem[]
  resolveNodeTitle: (nodeId?: string | null, nodeName?: string | null) => string
}) {
  const { t } = useTranslation()

  return (
    <Collapse
      items={[{
        key: 'eventTimeline',
        label: t('workflow.detail.eventTimeline'),
        children: history.length > 0 ? (
          <List
            size="small"
            dataSource={history}
            rowKey={(item) => String(item.id)}
            renderItem={(item) => (
              <List.Item>
                <Space size={8} wrap>
                  <span>{t(`workflow.detail.historyEvent.${HISTORY_EVENT[Number(item.eventType)] ?? 'unknown'}`, { type: item.eventType ?? '—' })}</span>
                  <Typography.Text type="secondary">
                    {`#${item.sequence || '—'}${item.nodeId ? ` · ${resolveNodeTitle(item.nodeId)}` : ''}`}
                  </Typography.Text>
                  <Typography.Text type="secondary">{formatDateTime(item.createTime)}</Typography.Text>
                </Space>
              </List.Item>
            )}
          />
        ) : <Empty description={t('workflow.detail.noEventHistory')} />,
      }]}
    />
  )
}
