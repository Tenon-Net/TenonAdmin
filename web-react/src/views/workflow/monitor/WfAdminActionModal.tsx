import { forwardRef, useCallback, useImperativeHandle, useRef, useState } from 'react'
import { Alert, App, Form, Input, Modal, Select } from 'antd'
import { useTranslation } from 'react-i18next'
import { UserSelect } from '@/components/UserSelect'
import { wfInstanceApi } from '@/api'
import { translateError } from '@/utils/error'
import { normalizeWfId } from '@/workflow/id'
import { classifyOutcome, useRequestKey } from '@/workflow/useRequestKey'
import type { WfInstanceDetail } from '@/types/workflow'
import { defaultMonitorNodeId, forceReturnTargetOptions, monitorNodeOptions, type MonitorNodeOption } from './nodes'

export type WfAdminInterventionKind = 'transfer' | 'terminate' | 'skip' | 'forceReturn'

export interface WfAdminActionModalHandle {
  open: (kind: WfAdminInterventionKind, rawId: number | string | null | undefined, preloaded?: WfInstanceDetail | null) => void
}

interface WfAdminActionModalProps {
  onCompleted: () => Promise<void> | void
}

export const WfAdminActionModal = forwardRef<WfAdminActionModalHandle, WfAdminActionModalProps>(
  function WfAdminActionModal({ onCompleted }, ref) {
    const { t } = useTranslation()
    const { message } = App.useApp()
    const requestKey = useRef(useRequestKey()).current
    const nodeSeq = useRef(0)

    const [kind, setKind] = useState<WfAdminInterventionKind | null>(null)
    const [rawInstanceId, setRawInstanceId] = useState<number | string | null>(null)
    const [reason, setReason] = useState('')
    const [toUserId, setToUserId] = useState<number | string | null>(null)
    const [nodeId, setNodeId] = useState<string | null>(null)
    const [targetNodeId, setTargetNodeId] = useState<string | null>(null)
    const [activeNodes, setActiveNodes] = useState<MonitorNodeOption[]>([])
    const [returnTargets, setReturnTargets] = useState<MonitorNodeOption[]>([])
    const [nodesLoading, setNodesLoading] = useState(false)
    const [submitting, setSubmitting] = useState(false)

    const needsActiveNode = kind === 'transfer' || kind === 'skip'
    const missingActiveNodes = needsActiveNode && !nodesLoading && activeNodes.length === 0

    const applyDetail = useCallback((next: WfAdminInterventionKind, detail: WfInstanceDetail) => {
      if (next === 'forceReturn') {
        setReturnTargets(forceReturnTargetOptions(detail, t('workflow.node.start')))
        setTargetNodeId(null)
        return
      }
      const nodes = monitorNodeOptions(detail)
      setActiveNodes(nodes)
      setNodeId(defaultMonitorNodeId(nodes))
    }, [t])

    useImperativeHandle(ref, () => ({
      open(next, rawId, preloaded) {
        if (submitting) return
        const seq = ++nodeSeq.current
        setKind(next)
        setRawInstanceId(rawId ?? null)
        setReason('')
        setToUserId(null)
        setNodeId(null)
        setTargetNodeId(null)
        setActiveNodes([])
        setReturnTargets([])
        setNodesLoading(false)
        requestKey.reset()

        const instanceId = normalizeWfId(rawId)
        if (next === 'terminate' || instanceId == null) return
        if (preloaded) {
          applyDetail(next, preloaded)
          return
        }
        setNodesLoading(true)
        void wfInstanceApi.get(instanceId).then((detail) => {
          if (seq !== nodeSeq.current) return
          applyDetail(next, detail)
        }).catch((e) => {
          if (seq === nodeSeq.current) message.error(translateError(e))
        }).finally(() => {
          if (seq === nodeSeq.current) setNodesLoading(false)
        })
      },
    }), [applyDetail, message, requestKey, submitting])

    const closeAdmin = useCallback(() => {
      if (submitting) return
      setKind(null)
    }, [submitting])

    const submitAdmin = useCallback(async () => {
      if (rawInstanceId == null || kind == null || missingActiveNodes) return
      const text = reason.trim()
      if (!text) {
        message.warning(t('workflow.monitor.reasonRequired'))
        return
      }
      const instanceId = normalizeWfId(rawInstanceId)
      if (instanceId == null) {
        message.warning(t('workflow.monitor.unsafeId'))
        return
      }
      const userId = normalizeWfId(toUserId)
      if (kind === 'transfer' && userId == null) {
        message.warning(t(toUserId == null
          ? 'workflow.monitor.admin.issue.targetRequired'
          : 'workflow.monitor.unsafeId'))
        return
      }
      if (needsActiveNode && activeNodes.length > 0 && !nodeId) {
        message.warning(t('workflow.monitor.admin.issue.ambiguousNode'))
        return
      }
      setSubmitting(true)
      try {
        const node = nodeId?.trim() || null
        const requestId = requestKey.value()
        if (kind === 'transfer') {
          if (userId == null) return
          await wfInstanceApi.forceTransfer({ instanceId, toUserId: userId, reason: text, nodeId: node, requestId })
        } else if (kind === 'forceReturn') {
          await wfInstanceApi.forceReturn({
            instanceId,
            reason: text,
            targetNodeId: targetNodeId?.trim() || null,
            requestId,
          })
        } else if (kind === 'terminate') {
          await wfInstanceApi.terminate({ instanceId, reason: text, requestId })
        } else {
          await wfInstanceApi.skip({ instanceId, reason: text, nodeId: node, requestId })
        }
        requestKey.settle('success')
        message.success(t('common.success'))
        setKind(null)
        await onCompleted()
      } catch (e) {
        requestKey.settle(classifyOutcome(e))
        message.error(translateError(e))
      } finally {
        setSubmitting(false)
      }
    }, [activeNodes.length, kind, message, missingActiveNodes, needsActiveNode, nodeId, onCompleted, rawInstanceId, reason, requestKey, t, targetNodeId, toUserId])

    const titleKey = kind === 'transfer' ? 'forceTransfer' : kind

    return (
      <Modal
        open={kind != null}
        title={kind ? t(`workflow.monitor.${titleKey}`) : ''}
        width="min(480px, calc(100vw - 32px))"
        confirmLoading={submitting}
        mask={{ closable: !submitting }}
        keyboard={!submitting}
        closable={!submitting}
        cancelButtonProps={{ disabled: submitting }}
        okButtonProps={{ disabled: nodesLoading || missingActiveNodes }}
        okText={t('common.confirm')}
        cancelText={t('common.cancel')}
        onCancel={closeAdmin}
        onOk={() => { void submitAdmin() }}
        destroyOnHidden
      >
        {missingActiveNodes ? (
          <Alert
            type="warning"
            showIcon
            style={{ marginBottom: 12 }}
            title={t('workflow.monitor.noAvailableNodes')}
          />
        ) : null}
        <Form layout="vertical">
          {kind === 'transfer' ? (
            <Form.Item label={t('workflow.monitor.targetUser')} required>
              <UserSelect
                source="workflow"
                value={toUserId ?? undefined}
                placeholder={t('workflow.monitor.targetUser')}
                onChange={(value) => { requestKey.reset(); setToUserId(value as number | string | null) }}
              />
            </Form.Item>
          ) : null}
          {needsActiveNode ? (
            <Form.Item label={t('workflow.monitor.nodeId')} required>
              <Select
                loading={nodesLoading}
                disabled={submitting || missingActiveNodes}
                value={nodeId ?? undefined}
                placeholder={t('workflow.monitor.nodeId')}
                options={activeNodes.map((node) => ({ label: node.name, value: node.id }))}
                onChange={(value) => { requestKey.reset(); setNodeId(value) }}
              />
            </Form.Item>
          ) : null}
          {kind === 'forceReturn' ? (
            <Form.Item label={t('workflow.monitor.returnTarget')}>
              <Select
                allowClear
                loading={nodesLoading}
                disabled={submitting}
                value={targetNodeId ?? undefined}
                placeholder={t('workflow.monitor.returnTargetPlaceholder')}
                options={returnTargets.map((node) => ({ label: node.name, value: node.id }))}
                onChange={(value) => { requestKey.reset(); setTargetNodeId(value ?? null) }}
              />
            </Form.Item>
          ) : null}
          <Form.Item label={t('workflow.monitor.reason')} required>
            <Input.TextArea
              value={reason}
              maxLength={512}
              showCount
              rows={3}
              onChange={(e) => { requestKey.reset(); setReason(e.target.value) }}
            />
          </Form.Item>
        </Form>
      </Modal>
    )
  },
)
