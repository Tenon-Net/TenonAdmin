<script setup lang="ts">
/** 流程实例详情中的审批记录时间线卡片。 */
import { NCard, NEmpty, NTag, NTimeline, NTimelineItem } from 'naive-ui'
import { useI18n } from 'vue-i18n'
import type { WfHisTask, WfTaskAction } from '@/types/workflow'
import { formatWorkflowDateTime, taskActionKey, taskActionTagType } from '@/workflow/statusLabels'

const props = defineProps<{
  hisTasks: WfHisTask[]
  resolveNodeTitle: (nodeId?: string | null, nodeName?: string | null) => string
}>()

const { t, te } = useI18n()

function actionLabel(a: WfTaskAction | undefined): string {
  return t(`workflow.action.${taskActionKey(a)}`, String(a ?? ''))
}

function userFallback(id?: number | string | null, name?: string | null) {
  const n = name?.trim()
  if (n) return n
  if (id == null || id === '') return ''
  return t('workflow.detail.userFallback', { id })
}

function transferText(item: WfHisTask) {
  if (item.transferToUserId == null) return ''
  const named = (item as WfHisTask & { transferToUserName?: string | null }).transferToUserName
  return userFallback(item.transferToUserId, named)
}

function signTargetText(item: WfHisTask) {
  if (item.targetUserId == null) return ''
  return userFallback(item.targetUserId)
}

function operatorText(item: WfHisTask) {
  if (Number(item.action) === 11) return t('workflow.detail.approvalProgress.system')
  const operator = userFallback(item.userId, item.operatorName)
  return item.isAutomatic
    ? t('workflow.detail.approvalProgress.automaticActor', { name: operator })
    : operator
}

function nobodySummary(item: WfHisTask): string {
  const [action, reason] = String(item.comment ?? '').split('|')
  const node = item.nodeName || item.nodeId || ''
  const reasonKey = `workflow.detail.nobody.reason.${reason}`
  const reasonText = reason && te(reasonKey) ? t(reasonKey) : t('workflow.detail.nobody.reason.noResolvedUsers')
  const target = transferText(item) || t('workflow.detail.approvalProgress.system')
  const actionText = action === 'autoPass'
    ? t('workflow.detail.nobody.action.autoPass')
    : action === 'transfer'
      ? t('workflow.detail.nobody.action.transfer', { name: target })
      : t('workflow.detail.nobody.action.block')
  return t('workflow.detail.nobody.summary', { node, reason: reasonText, action: actionText })
}

function commentCaption(action: WfTaskAction | undefined): string {
  if (action === 4) return t('workflow.detail.returnReason')
  if (action === 2) return t('workflow.detail.rejectReason')
  if (action === 12 || action === 13 || action === 14) return t('workflow.detail.adminReason')
  return t('workflow.detail.commentLabel')
}

function timelineType(item: WfHisTask): 'default' | 'success' | 'error' | 'info' | 'warning' {
  const a = item.action
  if (a === 1) return 'success'
  if (a === 2) return 'error'
  if (a === 3) return 'warning'
  return 'info'
}
</script>

<template>
  <n-card size="small" :bordered="false" :title="t('workflow.detail.timeline')" style="margin-top: 12px">
    <n-timeline v-if="props.hisTasks.length">
      <n-timeline-item
        v-for="item in props.hisTasks"
        :key="item.id"
        :type="timelineType(item)"
        :title="props.resolveNodeTitle(item.nodeId, item.nodeName)"
        :time="formatWorkflowDateTime(item.createTime)"
      >
        <div class="wf-rec">
          <div class="wf-rec-meta">
            <span v-if="operatorText(item)" class="wf-rec-who">{{ operatorText(item) }}</span>
            <n-tag size="small" :type="taskActionTagType(item.action)" :bordered="false">
              {{ actionLabel(item.action) }}
            </n-tag>
          </div>
          <blockquote v-if="Number(item.action) === 11" class="wf-comment">
            {{ nobodySummary(item) }}
          </blockquote>
          <blockquote v-else-if="item.comment" class="wf-comment">
            <span class="wf-comment-label">{{ commentCaption(item.action) }}</span>
            {{ item.comment }}
          </blockquote>
          <div v-if="Number(item.action) !== 11 && transferText(item)" class="wf-meta">
            {{ t('workflow.detail.transferTo', { name: transferText(item) }) }}
          </div>
          <div v-if="signTargetText(item)" class="wf-meta">
            {{ t('workflow.detail.signTarget', { name: signTargetText(item) }) }}
          </div>
        </div>
      </n-timeline-item>
    </n-timeline>
    <n-empty v-else :description="t('workflow.detail.noHistory')" size="small" />
  </n-card>
</template>

<style scoped>
.wf-rec-meta {
  display: flex;
  align-items: center;
  gap: 8px;
  flex-wrap: wrap;
}
.wf-rec-who {
  font-size: var(--font-size-sm);
  color: var(--color-text-secondary);
}
.wf-comment {
  margin: 8px 0 0;
  padding: 8px 10px;
  border-left: 3px solid var(--color-border-strong);
  background: var(--color-fill);
  border-radius: 0 var(--radius-sm) var(--radius-sm) 0;
  color: var(--color-text-secondary);
  font-size: var(--font-size-sm);
}
.wf-comment-label {
  display: block;
  margin-bottom: 4px;
  color: var(--color-text-tertiary);
  font-size: var(--font-size-xs);
}
.wf-meta {
  margin-top: 6px;
  font-size: var(--font-size-xs);
  color: var(--color-text-tertiary);
}
</style>
