<script setup lang="ts">
import { computed, onDeactivated, ref, shallowRef, watch } from 'vue'
import { NAlert, NButton, NForm, NFormItem, NInput, NModal, NSelect, NSpace, useMessage } from 'naive-ui'
import { useI18n } from 'vue-i18n'
import UserSelect from '@/components/UserSelect/index.vue'
import { wfInstanceApi } from '@/api'
import { translateError } from '@/utils/error'
import { normalizeWfId, type WfId } from '@/workflow/id'
import { classifyOutcome, useRequestKey } from '@/workflow/useRequestKey'
import type { WfInstanceDetail } from '@/types/workflow'
import { defaultMonitorNodeId, forceReturnTargetOptions, monitorNodeOptions, type MonitorNodeOption } from './nodes'

export type WfAdminInterventionKind = 'transfer' | 'terminate' | 'skip' | 'forceReturn'

const emit = defineEmits<{ completed: [] }>()

const { t } = useI18n()
const message = useMessage()
const requestKey = useRequestKey()

const show = shallowRef(false)
const adminKind = shallowRef<WfAdminInterventionKind>('terminate')
const targetInstanceId = shallowRef<number | string | null>(null)
const reason = shallowRef('')
const toUserId = shallowRef<WfId | null>(null)
const nodeId = shallowRef<string | null>(null)
const targetNodeId = shallowRef<string | null>(null)
const activeNodes = ref<MonitorNodeOption[]>([])
const returnTargets = ref<MonitorNodeOption[]>([])
const nodesLoading = shallowRef(false)
const submitting = shallowRef(false)
let nodeSeq = 0

const needsActiveNode = computed(() => adminKind.value === 'transfer' || adminKind.value === 'skip')
const missingActiveNodes = computed(() => needsActiveNode.value && !nodesLoading.value && activeNodes.value.length === 0)

const modalTitle = computed(() => {
  if (adminKind.value === 'transfer') return t('workflow.monitor.forceTransfer')
  if (adminKind.value === 'forceReturn') return t('workflow.monitor.forceReturn')
  return t(`workflow.monitor.${adminKind.value}`)
})

watch([reason, toUserId, nodeId, targetNodeId], () => requestKey.reset())
onDeactivated(() => { show.value = false })

function applyDetail(kind: WfAdminInterventionKind, detail: WfInstanceDetail) {
  if (kind === 'forceReturn') {
    returnTargets.value = forceReturnTargetOptions(detail, t('workflow.node.start'))
    targetNodeId.value = null
    return
  }
  const nodes = monitorNodeOptions(detail)
  activeNodes.value = nodes
  nodeId.value = defaultMonitorNodeId(nodes)
}

function open(kind: WfAdminInterventionKind, rawId: number | string | null | undefined, preloaded?: WfInstanceDetail | null) {
  if (submitting.value) return
  const seq = ++nodeSeq
  adminKind.value = kind
  targetInstanceId.value = rawId ?? null
  reason.value = ''
  toUserId.value = null
  nodeId.value = null
  targetNodeId.value = null
  activeNodes.value = []
  returnTargets.value = []
  nodesLoading.value = false
  requestKey.reset()
  show.value = true

  const instanceId = normalizeWfId(rawId)
  if (kind === 'terminate' || instanceId == null) return
  if (preloaded) {
    applyDetail(kind, preloaded)
    return
  }
  nodesLoading.value = true
  void wfInstanceApi.get(instanceId).then((detail) => {
    if (seq !== nodeSeq) return
    applyDetail(kind, detail)
  }).catch((e) => {
    if (seq === nodeSeq) message.error(translateError(e))
  }).finally(() => {
    if (seq === nodeSeq) nodesLoading.value = false
  })
}

defineExpose({ open })

async function submitAdmin() {
  if (targetInstanceId.value == null || missingActiveNodes.value) return
  const text = reason.value.trim()
  if (!text) {
    message.warning(t('workflow.monitor.reasonRequired'))
    return
  }
  const instanceId = normalizeWfId(targetInstanceId.value)
  if (instanceId == null) {
    message.warning(t('workflow.monitor.unsafeId'))
    return
  }
  const userId = normalizeWfId(toUserId.value)
  if (adminKind.value === 'transfer' && userId == null) {
    message.warning(t(toUserId.value == null
      ? 'workflow.monitor.admin.issue.targetRequired'
      : 'workflow.monitor.unsafeId'))
    return
  }
  if (needsActiveNode.value && activeNodes.value.length > 0 && !nodeId.value) {
    message.warning(t('workflow.monitor.admin.issue.ambiguousNode'))
    return
  }
  submitting.value = true
  try {
    const node = nodeId.value?.trim() || null
    const requestId = requestKey.value()
    if (adminKind.value === 'transfer') {
      await wfInstanceApi.forceTransfer({
        instanceId,
        toUserId: userId!,
        reason: text,
        nodeId: node,
        requestId,
      })
    } else if (adminKind.value === 'forceReturn') {
      await wfInstanceApi.forceReturn({
        instanceId,
        reason: text,
        targetNodeId: targetNodeId.value?.trim() || null,
        requestId,
      })
    } else if (adminKind.value === 'terminate') {
      await wfInstanceApi.terminate({ instanceId, reason: text, requestId })
    } else {
      await wfInstanceApi.skip({ instanceId, reason: text, nodeId: node, requestId })
    }
    requestKey.settle('success')
    message.success(t('common.success'))
    show.value = false
    emit('completed')
  } catch (e) {
    requestKey.settle(classifyOutcome(e))
    message.error(translateError(e))
  } finally {
    submitting.value = false
  }
}
</script>

<template>
  <n-modal
    v-model:show="show"
    preset="card"
    :title="modalTitle"
    :closable="!submitting"
    :close-on-esc="!submitting"
    :mask-closable="!submitting"
    style="width: min(480px, calc(100vw - 32px))"
  >
    <n-alert
      v-if="missingActiveNodes"
      type="warning"
      :bordered="false"
      style="margin-bottom: 12px"
    >
      {{ t('workflow.monitor.noAvailableNodes') }}
    </n-alert>
    <n-form>
      <n-form-item v-if="adminKind === 'transfer'" :label="t('workflow.monitor.targetUser')" required>
        <UserSelect v-model:value="toUserId" source="workflow" :disabled="submitting" :placeholder="t('workflow.monitor.targetUser')" />
      </n-form-item>
      <n-form-item
        v-if="needsActiveNode"
        :label="t('workflow.monitor.nodeId')"
        required
      >
        <n-select
          v-model:value="nodeId"
          :loading="nodesLoading"
          :disabled="submitting || missingActiveNodes"
          :options="activeNodes.map((node) => ({ label: node.name, value: node.id }))"
          :placeholder="t('workflow.monitor.nodeId')"
        />
      </n-form-item>
      <n-form-item
        v-if="adminKind === 'forceReturn'"
        :label="t('workflow.monitor.returnTarget')"
      >
        <n-select
          v-model:value="targetNodeId"
          clearable
          :loading="nodesLoading"
          :disabled="submitting"
          :options="returnTargets.map((node) => ({ label: node.name, value: node.id }))"
          :placeholder="t('workflow.monitor.returnTargetPlaceholder')"
        />
      </n-form-item>
      <n-form-item :label="t('workflow.monitor.reason')" required>
        <n-input v-model:value="reason" type="textarea" :disabled="submitting" :maxlength="512" show-count />
      </n-form-item>
    </n-form>
    <template #footer>
      <n-space justify="end">
        <n-button :disabled="submitting" @click="show = false">{{ t('common.cancel') }}</n-button>
        <n-button type="primary" :loading="submitting" :disabled="nodesLoading || submitting || missingActiveNodes" @click="submitAdmin">
          {{ t('common.confirm') }}
        </n-button>
      </n-space>
    </template>
  </n-modal>
</template>
