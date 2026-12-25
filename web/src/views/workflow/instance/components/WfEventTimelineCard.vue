<script setup lang="ts">
/** 流程实例详情中的引擎事件时间线折叠卡片。 */
import { NCard, NEmpty, NTimeline, NTimelineItem } from 'naive-ui'
import { useI18n } from 'vue-i18n'
import type { WfHistoryItem } from '@/types/workflow'
import { formatWorkflowDateTime } from '@/workflow/statusLabels'

const props = defineProps<{
  history: WfHistoryItem[]
  resolveNodeTitle: (nodeId?: string | null, nodeName?: string | null) => string
}>()

const { t } = useI18n()

function historyEventLabel(item: WfHistoryItem): string {
  const key: Record<number, string> = {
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
  return t(`workflow.detail.historyEvent.${key[Number(item.eventType)] ?? 'unknown'}`, {
    type: item.eventType ?? '—',
  })
}
</script>

<template>
  <n-card size="small" :bordered="false" style="margin-top: 12px">
    <details class="wf-event-details">
      <summary>{{ t('workflow.detail.eventTimeline') }}</summary>
      <n-timeline v-if="props.history.length" style="margin-top: 12px">
        <n-timeline-item
          v-for="item in props.history"
          :key="item.id"
          :title="historyEventLabel(item)"
          :time="formatWorkflowDateTime(item.createTime)"
        >
          <div class="wf-meta">
            #{{ item.sequence || '—' }}<span v-if="item.nodeId"> · {{ props.resolveNodeTitle(item.nodeId) }}</span>
          </div>
        </n-timeline-item>
      </n-timeline>
      <n-empty v-else :description="t('workflow.detail.noEventHistory')" size="small" />
    </details>
  </n-card>
</template>

<style scoped>
.wf-event-details > summary {
  cursor: pointer;
  color: var(--color-text-secondary);
  font-weight: 600;
}
.wf-meta {
  margin-top: 6px;
  font-size: var(--font-size-xs);
  color: var(--color-text-tertiary);
}
</style>
