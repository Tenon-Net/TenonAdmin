import { forwardRef, useCallback, useImperativeHandle, useRef, useState } from 'react'
import { App, Form, Input, Modal, Select } from 'antd'
import { useTranslation } from 'react-i18next'
import { UserSelect } from '@/components/UserSelect'
import { wfInstanceApi } from '@/api'
import { translateError } from '@/utils/error'
import { normalizeWfId } from '@/workflow/id'
import { classifyOutcome, useRequestKey } from '@/workflow/useRequestKey'
import type { WfInstanceDetail } from '@/types/workflow'
import { defaultMonitorNodeId, monitorNodeOptions } from './nodes'

export type WfAdminInterventionKind = 'transfer' | 'terminate' | 'skip'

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
    const [activeNodes, setActiveNodes] = useState<{ id: string; name: string }[]>([])
    const [nodesLoading, setNodesLoading] = useState(false)
    const [submitting, setSubmitting] = useState(false)

    useImperativeHandle(ref, () => ({
      open(next, rawId, preloaded) {
        if (submitting) return
        setKind(next)
        setRawInstanceId(rawId ?? null)
        setReason('')
        setToUserId(null)
        setNodeId(null)
        setActiveNodes([])
        requestKey.reset()

        const instanceId = normalizeWfId(rawId)
        if (next === 'terminate' || instanceId == null) return
        if (preloaded) {
          const nodes = monitorNodeOptions(preloaded)
          setActiveNodes(nodes)
          setNodeId(defaultMonitorNodeId(nodes))
          return
        }
        const seq = ++nodeSeq.current
        setNodesLoading(true)
        void wfInstanceApi.get(instanceId).then((detail) => {
          if (seq !== nodeSeq.current) return
          const nodes = monitorNodeOptions(detail)
          setActiveNodes(nodes)
          setNodeId(defaultMonitorNodeId(nodes))
        }).catch((e) => {
          if (seq === nodeSeq.current) message.error(translateError(e))
        }).finally(() => {
          if (seq === nodeSeq.current) setNodesLoading(false)
        })
      },
    }), [message, requestKey, submitting])

    const closeAdmin = useCallback(() => {
      if (submitting) return
      setKind(null)
    }, [submitting])

    const submitAdmin = useCallback(async () => {
      if (rawInstanceId == null || kind == null) return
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
      if (kind !== 'terminate' && activeNodes.length > 0 && !nodeId) {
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
    }, [activeNodes.length, kind, message, nodeId, onCompleted, rawInstanceId, reason, requestKey, t, toUserId])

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
        okButtonProps={{ disabled: nodesLoading }}
        okText={t('common.confirm')}
        cancelText={t('common.cancel')}
        onCancel={closeAdmin}
        onOk={() => { void submitAdmin() }}
        destroyOnHidden
      >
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
          {kind !== 'terminate' ? (
            <Form.Item label={t('workflow.monitor.nodeId')} required>
              <Select
                loading={nodesLoading}
                value={nodeId ?? undefined}
                placeholder={t('workflow.monitor.nodeId')}
                options={activeNodes.map((node) => ({ label: node.name, value: node.id }))}
                onChange={(value) => { requestKey.reset(); setNodeId(value) }}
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
