import { allowsWfAction } from '@/workflow/schema'
import { forwardRef, useEffect, useImperativeHandle, useMemo, useRef, useState, type KeyboardEvent, type RefObject } from 'react'
import { App, Button, Form, Input, Modal, Select, Space, Tag, Typography } from 'antd'
import { useTranslation } from 'react-i18next'
import { AppIcon } from '@/components/AppIcon'
import { UserSelect } from '@/components/UserSelect'
import { useConfirm } from '@/hooks/useConfirm'
import { wfInstanceApi, wfTaskApi } from '@/api'
import { findNode, flattenChain } from '@/workflow/model'
import { classifyOutcome, useRequestKey } from '@/workflow/useRequestKey'
import { normalizeWfId, wfIdEquals, type WfId } from '@/workflow/id'
import type { WfModel } from '@/workflow/schema'
import type { WfCurrentTask, WfInstanceDetail, WfTodoItem } from '@/types/workflow'
import { WfFormMount, type WfFormMountHandle } from '../../components/WfFormMount'
import { serializeVars, type WfVarRow } from '../../start/startForm'

export type WfTaskActionKind =
  | 'approve' | 'reject' | 'transfer' | 'return' | 'delegate'
  | 'addSign' | 'removeSign' | 'takeBack' | 'urge' | 'cancel' | 'resubmit'

const PENDING_ACTIONS: WfTaskActionKind[] = ['approve', 'reject', 'return', 'transfer', 'delegate', 'addSign', 'removeSign']
const USER_ACTIONS: WfTaskActionKind[] = ['transfer', 'delegate', 'addSign', 'removeSign']
const VARIABLE_ACTIONS: WfTaskActionKind[] = ['approve', 'reject', 'resubmit']
const NO_COMMENT_ACTIONS: WfTaskActionKind[] = ['urge', 'cancel', 'resubmit']

interface ActionFormValues {
  comment?: string
  toUserId?: WfId
  targetNodeId?: string
  varRows?: WfVarRow[]
  selectedUserIdsByNode?: Record<string, WfId[] | undefined>
}

function parseVarRows(json: string | null | undefined): WfVarRow[] {
  if (!json?.trim()) return [{ key: '', value: '' }]
  try {
    const parsed: unknown = JSON.parse(json)
    if (parsed && typeof parsed === 'object' && !Array.isArray(parsed)) {
      const entries = Object.entries(parsed as Record<string, unknown>)
      if (entries.length > 0) {
        return entries.map(([key, val]) => ({
          key,
          value: val == null ? '' : typeof val === 'string' ? val : JSON.stringify(val),
        }))
      }
    }
  } catch {
    // 非对象 JSON 保持原载荷，仅当用户主动编辑键值行时再覆盖。
  }
  return [{ key: '', value: '' }]
}

export interface WfTaskActionModalHandle {
  open: (kind: WfTaskActionKind) => void
}

interface WfTaskActionModalProps {
  instanceId: WfId | null
  detail: WfInstanceDetail | null
  replayModel: WfModel | null
  pendingTasks: WfTodoItem[]
  currentTasks: WfCurrentTask[]
  variablesJson: string | null
  formRuntimeRef: RefObject<WfFormMountHandle | null>
  onCompleted: () => Promise<void>
}

export const WfTaskActionModal = forwardRef<WfTaskActionModalHandle, WfTaskActionModalProps>(
  function WfTaskActionModal({
    instanceId,
    detail,
    replayModel,
    pendingTasks,
    currentTasks,
    variablesJson,
    formRuntimeRef,
    onCompleted,
  }, ref) {
    const { t } = useTranslation()
    const { message } = App.useApp()
    const { run } = useConfirm()
    const requestKey = useRef(useRequestKey()).current
    const generationRef = useRef(0)
    const resubmitFormRuntimeRef = useRef<WfFormMountHandle | null>(null)
    const [form] = Form.useForm<ActionFormValues>()
    const [action, setAction] = useState<WfTaskActionKind | null>(null)
    const [submitting, setSubmitting] = useState(false)
    const [selectedPendingTaskId, setSelectedPendingTaskId] = useState<WfId | null>(null)
    const [urgeTaskId, setUrgeTaskId] = useState<WfId | null>(null)
    const [resubmitVariablesJson, setResubmitVariablesJson] = useState<string | null>(null)
    const [resubmitVarsTouched, setResubmitVarsTouched] = useState(false)
    const pickedUserId = Form.useWatch('toUserId', form)

    const selectedPendingTask = pendingTasks.find((task) => wfIdEquals(task.taskId, selectedPendingTaskId))
    const currentNodeId = selectedPendingTask?.nodeId
      ?? (pendingTasks.length === 1 ? pendingTasks[0]?.nodeId : undefined)
      ?? (pendingTasks.length === 0 ? detail?.currentNodeIds?.[0] : undefined)
      ?? ''
    const currentNode = replayModel && currentNodeId ? findNode(replayModel.root, currentNodeId) : null
    const returnPolicy = currentNode?.props?.returnPolicy
    const returnTargetOptions = replayModel
      ? flattenChain(replayModel.root)
          .filter((node) => new Set(detail?.visitedNodeIds ?? []).has(node.id) && node.id !== currentNodeId)
          .map((node) => ({ label: node.name?.trim() || t(`workflow.node.${node.type}`), value: node.id }))
      : []
    const selfSelectNodes = replayModel
      ? flattenChain(replayModel.root).filter((node) => node.props?.assignee?.provider === 'selfSelect')
      : []
    const formSchema = replayModel?.formSchema ?? null
    const formMountPath = detail?.formComponent ?? detail?.model?.formComponent ?? null
    const blocksStarter = action === 'transfer' || action === 'delegate' || action === 'addSign'
    const starterDisabledIds = blocksStarter && detail?.starterUserId != null ? [detail.starterUserId] : []
    const starterPicked = blocksStarter
      && wfIdEquals(normalizeWfId(pickedUserId), normalizeWfId(detail?.starterUserId))

    const quickPresets = useMemo(() => {
      if (action === 'approve') return [t('workflow.detail.presetApprove2'), t('workflow.detail.presetApprove3')]
      if (action === 'reject') return [t('workflow.detail.presetReject1')]
      if (action === 'return') return [t('workflow.detail.presetReturn1')]
      return []
    }, [action, t])

    // 变量是幂等载荷的一部分。网络失败后若表单内容改变,下一次提交必须使用新请求键。
    useEffect(() => { requestKey.reset() }, [variablesJson, requestKey])

    // 路由复用到另一实例时丢弃旧草稿,避免把旧弹窗里的动作提交到新实例。
    useEffect(() => {
      generationRef.current += 1
      setAction(null)
      setSubmitting(false)
      setSelectedPendingTaskId(null)
      setUrgeTaskId(null)
      setResubmitVariablesJson(null)
      setResubmitVarsTouched(false)
      form.resetFields()
      requestKey.reset()
    }, [instanceId, form, requestKey])

    // 后台刷新可能替换任务集合；失效的旧选择不能继续进入 API 载荷。
    useEffect(() => {
      if (action === null) return
      setSelectedPendingTaskId((current) => pendingTasks.some((task) => wfIdEquals(task.taskId, current))
        ? current
        : pendingTasks.length === 1 ? normalizeWfId(pendingTasks[0]!.taskId) : null)
      setUrgeTaskId((current) => currentTasks.some((task) => wfIdEquals(task.taskId, current))
        ? current
        : action === 'urge' ? normalizeWfId(currentTasks[0]?.taskId) : null)
      requestKey.reset()
    }, [action, currentTasks, pendingTasks, requestKey])

    useImperativeHandle(ref, () => ({
      open(kind) {
        if (!allowsWfAction(detail?.model, kind)) return
        form.resetFields()
        setSelectedPendingTaskId(pendingTasks.length === 1 ? normalizeWfId(pendingTasks[0]!.taskId) : null)
        setUrgeTaskId(kind === 'urge' ? normalizeWfId(currentTasks[0]?.taskId) : null)
        setResubmitVariablesJson(variablesJson)
        setResubmitVarsTouched(false)
        if (kind === 'resubmit' && !formMountPath && !formSchema) {
          form.setFieldValue('varRows', parseVarRows(variablesJson))
        }
        if (kind !== 'urge') requestKey.reset()
        setAction(kind)
      },
    }), [currentTasks, detail?.model, form, formMountPath, formSchema, pendingTasks, requestKey, variablesJson])

    const taskIdFor = (kind: WfTaskActionKind): WfId | 0 => {
      if (kind === 'cancel' || kind === 'resubmit') return 0
      if (kind === 'urge') return urgeTaskId ?? 0
      if (kind === 'takeBack') return normalizeWfId(detail?.myTakeBackTaskId) ?? 0
      return selectedPendingTask?.taskId ?? 0
    }

    const onCommentKeyDown = (event: KeyboardEvent<HTMLTextAreaElement>) => {
      if ((event.ctrlKey || event.metaKey) && event.key === 'Enter') {
        event.preventDefault()
        void submit()
      }
    }

    const submit = async () => {
      const kind = action
      if (!kind || instanceId === null || !allowsWfAction(detail?.model, kind)) return
      const values = form.getFieldsValue()
      const toUserId = normalizeWfId(values.toUserId)

      if (USER_ACTIONS.includes(kind) && toUserId === null) {
        message.warning(t(`workflow.detail.${kind}Required`))
        return
      }
      if (blocksStarter && wfIdEquals(toUserId, normalizeWfId(detail?.starterUserId))) {
        message.error(t('workflow.detail.issue.starterNotAllowed'))
        return
      }
      if (kind === 'return' && returnPolicy === 'any' && !values.targetNodeId) {
        message.warning(t('workflow.detail.returnTargetRequired'))
        return
      }
      if ((kind === 'reject' || kind === 'return') && !values.comment?.trim()) {
        message.warning(t(kind === 'return' ? 'workflow.detail.returnReasonHint' : 'workflow.detail.commentRequired'))
        return
      }
      if ((values.comment?.trim().length ?? 0) > 1000) {
        message.warning(t('workflow.detail.commentTooLong'))
        return
      }
      const runtimeRef = kind === 'resubmit' ? resubmitFormRuntimeRef : formRuntimeRef
      if (VARIABLE_ACTIONS.includes(kind) && runtimeRef.current?.validate() === false) {
        message.warning(t('workflow.detail.formInvalid'))
        return
      }

      const taskId = taskIdFor(kind)
      if (kind !== 'cancel' && kind !== 'resubmit' && normalizeWfId(taskId) === null) {
        message.warning(t('workflow.detail.taskRequired'))
        return
      }

      setSubmitting(true)
      const generation = generationRef.current
      try {
        const requestId = kind === 'urge' ? undefined : requestKey.value()
        const body = {
          taskId,
          comment: values.comment?.trim() || null,
          toUserId: toUserId ?? 0,
          targetNodeId: values.targetNodeId ?? null,
          requestId,
          ...((kind === 'approve' || kind === 'reject') ? { variablesJson } : {}),
        }
        const dispatch = (): Promise<unknown> => {
          if (kind === 'approve') return wfTaskApi.approve(body)
          if (kind === 'reject') return wfTaskApi.reject(body)
          if (kind === 'transfer') return wfTaskApi.transfer(body)
          if (kind === 'return') return wfTaskApi.return(body)
          if (kind === 'delegate') return wfTaskApi.delegate(body)
          if (kind === 'addSign') return wfTaskApi.addSign(body)
          if (kind === 'removeSign') return wfTaskApi.removeSign(body)
          if (kind === 'takeBack') return wfTaskApi.takeBack(body)
          if (kind === 'urge') return wfTaskApi.urge({ taskId })
          if (kind === 'cancel') return wfInstanceApi.cancel({ instanceId, requestId })
          const picked = selfSelectNodes
            .map((node) => [node.id, values.selectedUserIdsByNode?.[node.id] ?? []] as const)
            .filter(([, ids]) => ids.length > 0)
          const nextResubmitVars = (formMountPath || formSchema)
            ? resubmitVariablesJson
            : (resubmitVarsTouched ? serializeVars(values.varRows ?? []) : resubmitVariablesJson)
          return wfInstanceApi.resubmit({
            instanceId,
            variablesJson: nextResubmitVars,
            selectedUserIdsByNode: Object.fromEntries(picked),
            requestId,
          })
        }
        const api = async (): Promise<unknown> => {
          if (kind === 'urge') return dispatch()
          try {
            const result = await dispatch()
            if (generation === generationRef.current) requestKey.settle('success')
            return result
          } catch (error) {
            if (generation === generationRef.current) requestKey.settle(classifyOutcome(error))
            throw error
          }
        }
        if (!await run(api, t('common.success'))) return
        if (generation !== generationRef.current) return
        setAction(null)
        await onCompleted()
      } finally {
        if (generation === generationRef.current) setSubmitting(false)
      }
    }

    const pendingTaskLabel = (task: WfTodoItem) =>
      task.nodeName || task.nodeId || t('workflow.detail.parallel.unknown')
    const currentTaskLabel = (task: WfCurrentTask) => {
      const node = task.nodeName || task.nodeId || t('workflow.detail.parallel.unknown')
      const pending = (task.participants ?? [])
        .filter((person) => Number(person.status) === 1)
        .map((person) => person.displayName?.trim() || t('workflow.detail.userFallback', { id: person.userId }))
      return pending.length ? `${node}：${pending.join('、')}` : node
    }
    const buildTaskOptions = <T extends { taskId?: WfId | null }>(
      items: readonly T[],
      getLabel: (item: T) => string,
    ) => {
      const counts = new Map<string, number>()
      for (const item of items) {
        const label = getLabel(item)
        counts.set(label, (counts.get(label) ?? 0) + 1)
      }
      const seen = new Map<string, number>()
      return items.map((item) => {
        const base = getLabel(item)
        const total = counts.get(base) ?? 0
        const index = (seen.get(base) ?? 0) + 1
        seen.set(base, index)
        return {
          label: total > 1 ? `${base} (${index})` : base,
          value: item.taskId as WfId,
        }
      })
    }

    return (
      <Modal
        open={action !== null}
        title={action ? t(`workflow.detail.${action}`) : undefined}
        width="min(480px, calc(100vw - 32px))"
        confirmLoading={submitting}
        mask={{ closable: !submitting }}
        keyboard={!submitting}
        closable={!submitting}
        cancelButtonProps={{ disabled: submitting }}
        okText={t('common.confirm')}
        cancelText={t('common.cancel')}
        onOk={() => void submit()}
        onCancel={() => { if (!submitting) setAction(null) }}
        destroyOnHidden
      >
        <Form
          form={form}
          layout="vertical"
          onValuesChange={(changed) => {
            requestKey.reset()
            if ('varRows' in changed) setResubmitVarsTouched(true)
          }}
        >
          {action && USER_ACTIONS.includes(action) ? (
            <Form.Item
              name="toUserId"
              label={t(`workflow.detail.${action}User`)}
              validateStatus={starterPicked ? 'error' : undefined}
              help={starterPicked ? t('workflow.detail.issue.starterNotAllowed') : undefined}
            >
              <UserSelect
                source="workflow"
                placeholder={t(`workflow.detail.${action}User`)}
                disabledIds={starterDisabledIds}
                disabledSuffix={t('workflow.detail.issue.starterNotAllowed')}
              />
            </Form.Item>
          ) : null}
          {action && PENDING_ACTIONS.includes(action) && pendingTasks.length > 1 ? (
            <Form.Item label={t('workflow.detail.targetTask')} required>
              <Select
                value={selectedPendingTaskId}
                placeholder={t('workflow.detail.targetTask')}
                options={buildTaskOptions(pendingTasks, pendingTaskLabel)}
                onChange={(next: WfId) => { requestKey.reset(); setSelectedPendingTaskId(next) }}
              />
            </Form.Item>
          ) : null}
          {action === 'urge' && currentTasks.length > 1 ? (
            <Form.Item label={t('workflow.detail.targetTask')} required>
              <Select
                value={urgeTaskId}
                placeholder={t('workflow.detail.targetTask')}
                options={buildTaskOptions(currentTasks, currentTaskLabel)}
                onChange={(next: WfId) => { requestKey.reset(); setUrgeTaskId(next) }}
              />
            </Form.Item>
          ) : null}
          {action === 'return' && returnPolicy === 'any' ? (
            <Form.Item name="targetNodeId" label={t('workflow.detail.returnTarget')} required>
              <Select placeholder={t('workflow.detail.returnTarget')} options={returnTargetOptions} />
            </Form.Item>
          ) : null}
          {action === 'resubmit' ? (
            <>
              {formMountPath || formSchema ? (
                <WfFormMount
                  ref={resubmitFormRuntimeRef}
                  formComponent={formMountPath}
                  formSchema={formSchema}
                  mode="start"
                  permissions={null}
                  definitionId={detail?.definitionId}
                  instanceId={detail?.id}
                  businessKey={detail?.businessKey}
                  variablesJson={resubmitVariablesJson}
                  status={detail?.status}
                  onVariablesChange={(next) => { requestKey.reset(); setResubmitVariablesJson(next) }}
                />
              ) : (
                <Form.Item label={t('workflow.start.variables')} extra={t('workflow.start.variablesHint')}>
                  <Form.List name="varRows">
                    {(fields, { add, remove }) => (
                      <Space orientation="vertical" size={8} style={{ width: '100%' }}>
                        {fields.map((field) => (
                          <Space key={field.key} size={8} style={{ width: '100%' }}>
                            <Form.Item name={[field.name, 'key']} noStyle>
                              <Input placeholder={t('workflow.start.varKey')} style={{ width: 160 }} />
                            </Form.Item>
                            <Form.Item name={[field.name, 'value']} noStyle>
                              <Input placeholder={t('workflow.start.varValue')} style={{ width: 220 }} />
                            </Form.Item>
                            <Button
                              type="text"
                              size="small"
                              aria-label={t('common.delete')}
                              icon={<AppIcon icon="ph:x" size={14} />}
                              onClick={() => {
                                setResubmitVarsTouched(true)
                                requestKey.reset()
                                remove(field.name)
                                if (fields.length === 1) add({ key: '', value: '' })
                              }}
                            />
                          </Space>
                        ))}
                        <Button
                          type="dashed"
                          size="small"
                          icon={<AppIcon icon="ph:plus" size={14} />}
                          onClick={() => {
                            setResubmitVarsTouched(true)
                            requestKey.reset()
                            add({ key: '', value: '' })
                          }}
                        >
                          {t('workflow.start.addVariable')}
                        </Button>
                      </Space>
                    )}
                  </Form.List>
                </Form.Item>
              )}
              {selfSelectNodes.map((node) => (
                <Form.Item key={node.id} name={['selectedUserIdsByNode', node.id]} label={node.name || t('workflow.start.selfSelect')}>
                  <UserSelect source="workflow" mode="multiple" placeholder={t('workflow.start.selfSelectHint')} />
                </Form.Item>
              ))}
            </>
          ) : null}
          {action && !NO_COMMENT_ACTIONS.includes(action) ? (
            <Form.Item
              name="comment"
              label={action === 'return'
                ? t('workflow.detail.returnReason')
                : action === 'reject' ? t('workflow.detail.rejectReason') : t('workflow.detail.commentLabel')}
              required={action === 'reject' || action === 'return'}
              extra={quickPresets.length > 0 ? (
                <Space size={4} wrap style={{ marginTop: 6 }}>
                  <Typography.Text type="secondary" style={{ fontSize: 'var(--font-size-xs)' }}>
                    {t('workflow.detail.quickComments')}：
                  </Typography.Text>
                  {quickPresets.map((preset) => (
                    <Tag
                      key={preset}
                      style={{ cursor: 'pointer', marginInlineEnd: 0 }}
                      onClick={() => {
                        if (submitting) return
                        requestKey.reset()
                        form.setFieldValue('comment', preset)
                      }}
                    >
                      {preset}
                    </Tag>
                  ))}
                </Space>
              ) : undefined}
            >
              <Input.TextArea
                rows={3}
                maxLength={1000}
                showCount
                onKeyDown={onCommentKeyDown}
                placeholder={action === 'return'
                  ? t('workflow.detail.returnReasonHint')
                  : action === 'reject' ? t('workflow.detail.commentRequired') : t('workflow.detail.commentHint')}
              />
            </Form.Item>
          ) : null}
        </Form>
      </Modal>
    )
  },
)
