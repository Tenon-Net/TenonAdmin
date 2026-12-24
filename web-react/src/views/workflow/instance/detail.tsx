// 审批实例详情:摘要 + 流程图回放 + 并行分支 + 业务表单 + 审批记录 + 事件流 + 全套办理动词。
// 约定式路由:views/workflow/instance/detail.tsx → /workflow/instance/:id/detail。对应 Vue 侧 instance/detail.vue。
import { allowsWfAction } from '@/workflow/schema'
import { useCallback, useEffect, useMemo, useRef, useState } from 'react'
import {
  Alert,
  App,
  Button,
  Card,
  Collapse,
  Descriptions,
  Dropdown,
  Empty,
  List,
  Result,
  Space,
  Tag,
  Timeline,
  Typography,
  type MenuProps,
} from 'antd'
import { useTranslation } from 'react-i18next'
import { useLocation, useNavigate, useParams } from 'react-router-dom'
import { Can } from '@/components/Can'
import { DetailPage } from '@/components/DetailPage'
import { useHasPerm } from '@/stores/auth'
import { useTabsStore } from '@/stores/tabs'
import { useUserStore } from '@/stores/user'
import { wfInstanceApi } from '@/api'
import { translateError } from '@/utils/error'
import { mergeWfFormPermissions, observerHiddenFields } from '@/workflow/formRuntime'
import { projectWfRuntimeModel } from '@/workflow/formSchema'
import { normalizeWfId, wfIdEquals, type WfId } from '@/workflow/id'
import { findNode } from '@/workflow/model'
import { runtimeStatusKey } from '@/workflow/runtimeStatus'
import {
  formatDateTime,
  instanceStatusColor,
  normalizeInstanceStatus,
  normalizeTaskAction,
  taskActionColor,
} from '@/workflow/statusLabels'
import type { WfButtonLabels, WfFormFieldPerm } from '@/workflow/schema'
import type { WfHistoryItem, WfInstanceDetail, WfTodoItem } from '@/types/workflow'
import { WfFormMount, type WfFormMountHandle } from '../components/WfFormMount'
import { WfNodeTree } from '../definition/components/WfNodeTree'
import { CurrentApprovalSummary, WfApprovalDetailModal } from './WfApprovalProgress'
import {
  WfTaskActionModal,
  type WfTaskActionKind,
  type WfTaskActionModalHandle,
} from './components/WfTaskActionModal'
import {
  WfAdminActionModal,
  type WfAdminActionModalHandle,
  type WfAdminInterventionKind,
} from '../monitor/WfAdminActionModal'
import { buildApprovalProgress, type WfApprovalNodeProgress } from './approvalProgress'
import './approval-progress.css'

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
const TIMELINE_COLOR: Record<string, string> = { success: 'green', error: 'red', warning: 'orange', processing: 'blue' }

/** 事件流 eventType → 文案键(与 Vue detail 同一张表)。 */
const HISTORY_EVENT: Record<number, string> = {
  1: 'instanceStarted',
  2: 'instanceCompleted',
  3: 'nodeEnter',
  4: 'nodeLeave',
  7: 'taskCreated',
  8: 'taskCompleted',
  12: 'resubmitted',
  13: 'rejectRouted',
  14: 'taskReturned',
  17: 'parallelFork',
  18: 'parallelArmCompleted',
  19: 'parallelJoined',
  20: 'parallelCancelled',
  21: 'nobodyHandled',
  22: 'adminForceTransferred',
  23: 'adminSkipped',
}

interface ResubmitEligibility {
  isStarter: boolean
  isRunning: boolean
  currentTasks: readonly unknown[]
  pendingTasks: readonly unknown[]
  history: readonly Pick<WfHistoryItem, 'eventType' | 'sequence' | 'createTime' | 'id'>[]
  forks: readonly { status?: number | string | null }[]
}

/** 只有最近一次重提之后又发生过退回,且实例确实停在可重提态时才允许发起人重提。 */
export function canResubmitInstance({
  isStarter, isRunning, currentTasks, pendingTasks, history, forks,
}: ResubmitEligibility): boolean {
  if (!isStarter || !isRunning || currentTasks.length > 0 || pendingTasks.length > 0) return false
  if (forks.some((fork) => Number(fork.status) === 1)) return false
  const lifecycle = history
    .filter((item) => Number(item.eventType) === 12 || Number(item.eventType) === 14)
    .sort((a, b) =>
      Number(a.sequence ?? 0) - Number(b.sequence ?? 0)
      || String(a.createTime ?? '').localeCompare(String(b.createTime ?? ''))
      || String(a.id ?? '').localeCompare(String(b.id ?? '')))
  return Number(lifecycle.at(-1)?.eventType) === 14
}

export default function WfInstanceDetailPage() {
  const { t, i18n } = useTranslation()
  const hasPerm = useHasPerm()
  const { message } = App.useApp()
  const navigate = useNavigate()
  const { pathname, search } = useLocation()
  const { id } = useParams<{ id: string }>()
  const removeTab = useTabsStore((s) => s.removeTab)
  const setTitle = useTabsStore((s) => s.setTitle)
  const myUserId = useUserStore((s) => s.userInfo?.userId)
  const setTitleRef = useRef(setTitle)
  setTitleRef.current = setTitle
  const tRef = useRef(t)
  tRef.current = t

  const uid = normalizeWfId(id)
  const [loading, setLoading] = useState(false)
  const [loadError, setLoadError] = useState<string | null>(null)
  const [loadedDetail, setLoadedDetail] = useState<WfInstanceDetail | null>(null)
  const [history, setHistory] = useState<WfHistoryItem[]>([])
  const [formVariablesJson, setFormVariablesJson] = useState<string | null>(null)
  const [inspectedProgress, setInspectedProgress] = useState<WfApprovalNodeProgress | null>(null)
  const formRuntimeRef = useRef<WfFormMountHandle | null>(null)
  const actionModalRef = useRef<WfTaskActionModalHandle | null>(null)
  const adminModalRef = useRef<WfAdminActionModalHandle | null>(null)
  // uid 连换或动作后重载时,只认最后一次请求的结果。
  const seqRef = useRef(0)

  const load = useCallback(async (instanceId: WfId | null) => {
    const seq = ++seqRef.current
    if (instanceId === null) {
      setLoadedDetail(null)
      setHistory([])
      setLoadError(tRef.current('workflow.detail.loadInvalid'))
      setLoading(false)
      return
    }
    setLoading(true)
    setLoadError(null)
    try {
      const [loaded, loadedHistory] = await Promise.all([
        wfInstanceApi.get(instanceId),
        wfInstanceApi.history(instanceId),
      ])
      if (seq !== seqRef.current) return
      setLoadedDetail(loaded)
      setHistory(loadedHistory)
      setFormVariablesJson(loaded.variablesJson ?? null)
      setTitleRef.current(pathname, loaded.definitionName || tRef.current('workflow.detail.title'))
    } catch (e) {
      if (seq !== seqRef.current) return
      const text = translateError(e)
      message.error(text)
      setLoadedDetail(null)
      setHistory([])
      setLoadError(text)
    } finally {
      if (seq === seqRef.current) setLoading(false)
    }
  }, [message, pathname])

  useEffect(() => { void load(uid) }, [uid, load])

  // 路由先变、详情请求后完成时,旧实例仍可能留在 state；身份不匹配期间不暴露任何旧操作或载荷。
  const loadedDetailId = normalizeWfId(loadedDetail?.id)
  const detail = uid !== null && loadedDetailId !== null && wfIdEquals(uid, loadedDetailId) ? loadedDetail : null

  // 路由态详情:只接受本模块列表路径(?from=/workflow/...),避免 query 把返回做成外链。
  const onBack = useCallback(() => {
    const from = new URLSearchParams(search).get('from')
    const listPath = typeof from === 'string' && from.startsWith('/workflow/') && !from.includes('://') && !from.includes('\\')
      ? from
      : '/workflow/todo'
    removeTab(pathname, pathname)
    navigate(listPath)
  }, [removeTab, pathname, search, navigate])

  const replayModel = useMemo(() => projectWfRuntimeModel(detail?.model), [detail])

  const myPendingTasks = useMemo<WfTodoItem[]>(() => {
    if (detail?.myPendingTasks?.length) return detail.myPendingTasks
    return detail?.myPendingTask ? [detail.myPendingTask] : []
  }, [detail])

  const currentTasks = useMemo(() => detail?.currentTasks ?? [], [detail])
  const pastTasks = useMemo(() => detail?.pastTasks ?? [], [detail])
  const forks = detail?.parallelForks ?? []
  const hisTasks = useMemo(() => detail?.hisTasks ?? [], [detail])
  const approvalProgress = useMemo(
    () => buildApprovalProgress(currentTasks, pastTasks, hisTasks),
    [currentTasks, pastTasks, hisTasks],
  )

  const isStarter = useMemo(() => {
    const starter = detail?.starterUserId
    if (starter == null) return false
    if (myUserId == null) return true
    return String(starter) === String(myUserId)
  }, [detail, myUserId])

  const isRunning = Number(detail?.status) === 1
  const hasApproveHistory = hisTasks.some((item) => Number(item.action) === 1)

  // 多 Token 时没有唯一目标节点,按钮文案保持通用;目标 task 与节点策略由办理弹窗自行管理。
  const currentNodeId = myPendingTasks.length === 1
    ? myPendingTasks[0]?.nodeId ?? ''
    : myPendingTasks.length === 0 ? detail?.currentNodeIds?.[0] ?? '' : ''
  const currentNode = useMemo(
    () => (replayModel && currentNodeId ? findNode(replayModel.root, currentNodeId) : null),
    [replayModel, currentNodeId],
  )

  const formSchema = replayModel?.formSchema ?? null
  const formMountPath = detail?.formComponent ?? detail?.model?.formComponent ?? null
  const formMode = myPendingTasks.length > 0 ? 'approve' as const : 'view' as const

  // 办理人只看自己节点的字段权限。没有待办也没有审批历史的人按观察者处理:不是每个节点都隐藏的字段保持可见。
  const formPermissions = useMemo<WfFormFieldPerm[] | null>(() => {
    if (!replayModel) return null
    const ownNodeIds = myPendingTasks.length > 0
      ? myPendingTasks.map((task) => task.nodeId).filter((nodeId): nodeId is string => !!nodeId)
      : hisTasks
          .filter((task) => task.userId != null && myUserId != null && String(task.userId) === String(myUserId))
          .map((task) => task.nodeId)
          .filter((nodeId): nodeId is string => !!nodeId)
    if (ownNodeIds.length > 0) {
      const permissions = ownNodeIds
        .map((nodeId) => findNode(replayModel.root, nodeId))
        .filter((node) => node?.type === 'approval')
        .flatMap((node) => node?.props?.formPerms ?? [])
      // 空权限表表示节点没有授予任何可编辑字段,不能退回「全部可改」。
      return mergeWfFormPermissions(permissions)
    }
    // 阻断节点没有办理人,不能用它的隐藏权限把已提交的金额/事由抠掉。
    const blockedIds = new Set(detail?.blockedNodeIds ?? [])
    const visibleNodeIds = (ids: readonly string[] | null | undefined) =>
      (ids ?? []).filter((nodeId) => !blockedIds.has(nodeId))
    const currentIds = visibleNodeIds(detail?.currentNodeIds)
    const candidateIds = currentIds.length > 0 ? currentIds : visibleNodeIds(detail?.visitedNodeIds)
    const hidden = observerHiddenFields(
      candidateIds.map((nodeId) => findNode(replayModel.root, nodeId)),
      replayModel.formSchema?.fields.map((field) => field.key) ?? [],
    )
    return hidden.length ? hidden : null
  }, [replayModel, myPendingTasks, detail, hisTasks, myUserId])

  const buttonLabels: WfButtonLabels = currentNode?.props?.buttonLabels ?? {}
  const canUrge = isStarter && isRunning && currentTasks.length > 0
  const allowed = (action: WfTaskActionKind) => allowsWfAction(detail?.model, action)
  const canCancel = allowed('cancel') && isStarter && isRunning && !hasApproveHistory
  const awaitingResubmit = canResubmitInstance({
    isStarter,
    isRunning,
    currentTasks,
    pendingTasks: myPendingTasks,
    history,
    forks,
  })
  const canResubmit = awaitingResubmit && allowed('resubmit')
  const canTakeBack = isRunning
    && normalizeWfId(detail?.myTakeBackTaskId) !== null
    && normalizeWfId(myUserId) !== null

  const btnText = (kind: keyof WfButtonLabels, fallbackKey: string) =>
    buttonLabels[kind]?.trim() || t(fallbackKey)

  // 同意、拒绝、退回留在外面;转办、委托、加签、减签和催办收进「更多」。
  const moreItems: NonNullable<MenuProps['items']> = []
  if (myPendingTasks.length > 0) {
    if (allowed('transfer')) moreItems.push({ key: 'transfer', label: btnText('transfer', 'workflow.detail.transfer') })
    if (allowed('delegate')) moreItems.push({ key: 'delegate', label: btnText('delegate', 'workflow.detail.delegate') })
    if (hasPerm('POST:/api/v1/workflow/task/add-sign')) {
      moreItems.push({ key: 'addSign', label: t('workflow.detail.addSign') })
    }
    if (hasPerm('POST:/api/v1/workflow/task/remove-sign')) {
      moreItems.push({ key: 'removeSign', label: t('workflow.detail.removeSign') })
    }
    if (canUrge) moreItems.push({ key: 'urge', label: btnText('urge', 'workflow.detail.urge') })
  }

  const variableRows = useMemo(() => {
    const json = formVariablesJson
    if (!json?.trim()) return []
    try {
      const parsed: unknown = JSON.parse(json)
      if (parsed && typeof parsed === 'object' && !Array.isArray(parsed)) {
        return Object.entries(parsed as Record<string, unknown>).map(([key, value]) => ({
          key,
          value: typeof value === 'string' ? value : JSON.stringify(value),
        }))
      }
    } catch {
      return [{ key: '', value: json }]
    }
    return [{ key: '', value: json }]
  }, [formVariablesJson])

  const openAction = (kind: WfTaskActionKind) => actionModalRef.current?.open(kind)

  const nodeTitle = (nodeId?: string | null, nodeName?: string | null) => {
    const named = nodeName?.trim()
    if (named) return named
    const fromModel = nodeId && replayModel ? findNode(replayModel.root, nodeId)?.name?.trim() : ''
    return fromModel || t('workflow.detail.parallel.unknown')
  }

  const userFallback = (userId: number | string | null | undefined) =>
    userId == null || userId === '' ? '' : t('workflow.detail.userFallback', { id: userId })
  const operatorName = (name: string | null | undefined, userId: number | string | null | undefined) =>
    name?.trim() || (Number(userId) > 0 ? userFallback(userId) : t('workflow.detail.approvalProgress.system'))
  const nobodySummary = (item: { nodeName?: string | null; nodeId?: string | null; comment?: string | null; transferToUserName?: string | null; transferToUserId?: number | string | null }) => {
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

  const returnedToStarter = Boolean(detail?.returnedToStarter)
  const adminItems: NonNullable<MenuProps['items']> = []
  if (isRunning) {
    if (!returnedToStarter && hasPerm('POST:/api/v1/workflow/instance/force-transfer')) {
      adminItems.push({ key: 'transfer', label: t('workflow.monitor.forceTransfer') })
    }
    if (!returnedToStarter && hasPerm('POST:/api/v1/workflow/instance/skip')) {
      adminItems.push({ key: 'skip', label: t('workflow.monitor.skip') })
    }
    if (
      !returnedToStarter
      && detail?.model?.allowDirectResubmit !== false
      && hasPerm('POST:/api/v1/workflow/instance/force-return')
    ) {
      adminItems.push({ key: 'forceReturn', label: t('workflow.monitor.forceReturn') })
    }
    if (hasPerm('POST:/api/v1/workflow/instance/terminate')) {
      adminItems.push({ key: 'terminate', label: t('workflow.monitor.terminate'), danger: true })
    }
  }

  const hasActions = myPendingTasks.length > 0 || canUrge || canCancel || canResubmit || canTakeBack || adminItems.length > 0

  const latestHisTask = hisTasks.length > 0 ? hisTasks[hisTasks.length - 1] : null
  const latestAction = Number(latestHisTask?.action)
  const returnNotice = latestAction === 4 || latestAction === 15 ? latestHisTask : null
  const returnTargetLabel = useMemo(() => {
    if (!returnNotice) return ''
    for (let i = history.length - 1; i >= 0; i -= 1) {
      const item = history[i]
      if (!item || Number(item.eventType) !== 14 || !item.payloadJson) continue
      try {
        const payload = JSON.parse(item.payloadJson) as { targetNodeId?: unknown }
        if (typeof payload.targetNodeId !== 'string' || !payload.targetNodeId) return ''
        const node = replayModel ? findNode(replayModel.root, payload.targetNodeId) : null
        return node?.name?.trim() || payload.targetNodeId
      } catch {
        return ''
      }
    }
    return ''
  }, [history, replayModel, returnNotice])

  return (
    <DetailPage
      title={detail?.definitionName || t('workflow.detail.title')}
      loading={loading}
      onBack={onBack}
      actions={
        detail && hasActions ? (
          <Space size={8} wrap>
            {myPendingTasks.length > 0 ? (
              <>
                <Button type="primary" onClick={() => openAction('approve')}>
                  {btnText('approve', 'workflow.detail.approve')}
                </Button>
                <Button danger onClick={() => openAction('reject')}>
                  {btnText('reject', 'workflow.detail.reject')}
                </Button>
                {allowed('return') ? <Button onClick={() => openAction('return')}>{btnText('return', 'workflow.detail.return')}</Button> : null}
                {moreItems.length > 0 ? (
                  <Dropdown
                    menu={{ items: moreItems, onClick: ({ key }) => openAction(key as WfTaskActionKind) }}
                    trigger={['click']}
                  >
                    <Button>{t('common.more')}</Button>
                  </Dropdown>
                ) : null}
              </>
            ) : null}
            {canTakeBack ? (
              <Can code="POST:/api/v1/workflow/task/take-back">
                <Button onClick={() => openAction('takeBack')}>{t('workflow.detail.takeBack')}</Button>
              </Can>
            ) : null}
            {canUrge && myPendingTasks.length === 0 ? (
              <Button onClick={() => openAction('urge')}>{btnText('urge', 'workflow.detail.urge')}</Button>
            ) : null}
            {canCancel ? <Button onClick={() => openAction('cancel')}>{t('workflow.detail.cancel')}</Button> : null}
            {canResubmit ? (
              <Button type="primary" onClick={() => openAction('resubmit')}>{t('workflow.detail.resubmit')}</Button>
            ) : null}
            {adminItems.length > 0 ? (
              <Dropdown
                menu={{
                  items: adminItems,
                  onClick: ({ key }) => adminModalRef.current?.open(key as WfAdminInterventionKind, uid, detail),
                }}
                trigger={['click']}
              >
                <Button>{t('workflow.monitor.adminActions')}</Button>
              </Dropdown>
            ) : null}
          </Space>
        ) : null
      }
    >
      {!detail && loadError && !loading ? (
        <Result
          status="error"
          title={t('workflow.detail.loadFailed')}
          subTitle={loadError}
          extra={uid !== null ? (
            <Button type="primary" onClick={() => void load(uid)}>{t('workflow.detail.retry')}</Button>
          ) : null}
        />
      ) : null}

      {detail ? (
        <Space orientation="vertical" size={12} style={{ width: '100%' }}>
          {detail.returnedToStarter ? (
            <Alert type="warning" showIcon title={t('workflow.detail.returnedHint')} />
          ) : (detail.blockedNodeIds?.length ?? 0) > 0 ? (
            <Alert
              type="warning"
              showIcon
              title={t('workflow.detail.blockedHint', {
                name: (detail.blockedNodeIds ?? [])
                  .map((id) => (replayModel ? findNode(replayModel.root, id)?.name : '') || id)
                  .join('、'),
              })}
            />
          ) : null}
          {returnNotice ? (
            <Alert
              type="warning"
              showIcon
              title={t('workflow.detail.returnReason')}
              description={(
                <div>
                  <div>{returnNotice.comment?.trim() || t('workflow.detail.returnReasonEmpty')}</div>
                  {returnTargetLabel ? (
                    <div style={{ marginTop: 4 }}>{t('workflow.detail.returnTo', { name: returnTargetLabel })}</div>
                  ) : null}
                </div>
              )}
            />
          ) : null}
          <Card size="small" title={t('workflow.detail.summary')}>
            <Descriptions
              size="small" column={{ xs: 1, sm: 2 }}
              items={[
                {
                  key: 'definition', label: t('workflow.detail.definition'),
                  children: `${detail.definitionName ?? '—'}${detail.version ? ` (v${detail.version})` : ''}`,
                },
                {
                  key: 'starter', label: t('workflow.detail.starter'),
                  children: detail.starterName?.trim()
                    || (detail.starterUserId != null && detail.starterUserId !== ''
                      ? t('workflow.detail.userFallback', { id: detail.starterUserId })
                      : '—'),
                },
                {
                  key: 'status', label: t('common.status'),
                  children: (
                    <Tag color={runtimeStatusKey(detail) ? 'gold' : instanceStatusColor(detail.status)}>
                      {t(`workflow.status.${runtimeStatusKey(detail) ?? normalizeInstanceStatus(detail.status)}`)}
                    </Tag>
                  ),
                },
                { key: 'businessKey', label: t('workflow.detail.businessKey'), children: detail.businessKey || '—' },
                { key: 'createTime', label: t('workflow.detail.createTime'), children: formatDateTime(detail.createTime) },
              ]}
            />
            <CurrentApprovalSummary tasks={currentTasks} progress={approvalProgress} />
            {variableRows.length > 0 && !formSchema ? (
              <Descriptions
                size="small" column={1} style={{ marginTop: 12 }}
                items={variableRows.map((row, index) => ({
                  key: row.key || String(index),
                  label: row.key || t('workflow.detail.variables'),
                  children: row.value,
                }))}
              />
            ) : null}
          </Card>

          {replayModel ? (
            <Card size="small" title={t('workflow.detail.replay')}>
              <div style={{ overflow: 'auto' }}>
                <WfNodeTree
                  model={replayModel}
                  readonly
                  visitedIds={detail.visitedNodeIds ?? []}
                  currentIds={detail.currentNodeIds ?? []}
                  blockedIds={detail.blockedNodeIds ?? []}
                  runtimeProgress={approvalProgress}
                  onInspectApproval={setInspectedProgress}
                  onModelChange={() => {}}
                  onSelect={() => {}}
                />
              </div>
            </Card>
          ) : null}

          {forks.length > 0 && (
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
                                <span>{arm.armId}</span>
                                <Tag color={armStatus?.color ?? 'default'}>
                                  {t(`workflow.detail.parallel.${armStatus?.key ?? 'unknown'}`)}
                                </Tag>
                                <Typography.Text type="secondary">
                                  {arm.currentNodeId
                                    ? `${arm.currentNodeName || arm.currentNodeId} · ${t('workflow.detail.parallel.token')} #${arm.childTokenId}`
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
          )}

          {formMountPath || formSchema ? (
            <Card size="small" title={t('workflow.detail.form')}>
              <WfFormMount
                ref={formRuntimeRef}
                formComponent={formMountPath}
                formSchema={formSchema}
                mode={formMode}
                permissions={formPermissions}
                definitionId={detail.definitionId}
                instanceId={detail.id}
                businessKey={detail.businessKey}
                variablesJson={formVariablesJson}
                status={detail.status}
                onVariablesChange={setFormVariablesJson}
              />
            </Card>
          ) : null}

          <Card size="small" title={t('workflow.detail.timeline')}>
            {hisTasks.length > 0 ? (
              <Timeline
                items={hisTasks.map((item) => ({
                  color: TIMELINE_COLOR[taskActionColor(item.action)] ?? 'gray',
                  content: (
                    <Space orientation="vertical" size={4}>
                      <Space size={8} wrap>
                        <strong>{nodeTitle(item.nodeId, item.nodeName)}</strong>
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
                          {`#${item.sequence || '—'} · ${t('workflow.detail.parallel.token')} #${item.tokenId ?? '—'} · NodeVisit #${item.nodeVisitId ?? '—'}${item.nodeId ? ` · ${nodeTitle(item.nodeId)}` : ''}`}
                        </Typography.Text>
                        <Typography.Text type="secondary">{formatDateTime(item.createTime)}</Typography.Text>
                      </Space>
                    </List.Item>
                  )}
                />
              ) : <Empty description={t('workflow.detail.noEventHistory')} />,
            }]}
          />
        </Space>
      ) : null}

      <WfTaskActionModal
        ref={actionModalRef}
        instanceId={uid}
        detail={detail}
        replayModel={replayModel}
        pendingTasks={myPendingTasks}
        currentTasks={currentTasks}
        variablesJson={detail ? formVariablesJson : null}
        formRuntimeRef={formRuntimeRef}
        onCompleted={async () => { if (uid !== null) await load(uid) }}
      />
      <WfAdminActionModal
        ref={adminModalRef}
        onCompleted={async () => { if (uid !== null) await load(uid) }}
      />
      <WfApprovalDetailModal
        progress={inspectedProgress}
        open={inspectedProgress !== null}
        onClose={() => setInspectedProgress(null)}
      />
    </DetailPage>
  )
}
