<script setup lang="ts">
/** 流程实例详情中的并行分支状态卡片。 */
import { NCard, NTag } from 'naive-ui'
import { useI18n } from 'vue-i18n'
import type { WfParallelArm, WfParallelFork } from '@/types/workflow'
import { findNode } from '@/workflow/model'
import type { WfModel } from '@/workflow/schema'

const props = defineProps<{
  forks: WfParallelFork[]
  model?: WfModel | null
}>()

const { t } = useI18n()

function armLabel(fork: WfParallelFork, arm: WfParallelArm): string {
  const projected = arm.armName?.trim()
  if (projected) return projected
  if (props.model && fork.nodeId) {
    const modelName = findNode(props.model.root, fork.nodeId)
      ?.parallelArms?.find((item) => item.id === arm.armId)
      ?.name?.trim()
    if (modelName) return modelName
  }
  return arm.armId || ''
}

function parallelForkStatusLabel(status: WfParallelFork['status']): string {
  const key: Record<number, string> = { 1: 'waiting', 2: 'joined', 3: 'cancelled' }
  return t(`workflow.detail.parallel.${key[Number(status)] ?? 'unknown'}`)
}

function parallelArmStatusLabel(status: WfParallelArm['status']): string {
  const key: Record<number, string> = { 1: 'active', 2: 'completed', 3: 'cancelled' }
  return t(`workflow.detail.parallel.${key[Number(status)] ?? 'unknown'}`)
}

function parallelTagType(status: WfParallelFork['status'] | WfParallelArm['status']): 'default' | 'success' | 'warning' | 'info' {
  if (Number(status) === 2) return 'success'
  if (Number(status) === 3) return 'warning'
  return 'info'
}
</script>

<template>
  <n-card
    size="small"
    :bordered="false"
    :title="t('workflow.detail.parallel.title')"
    style="margin-top: 12px"
  >
    <div v-for="fork in forks" :key="fork.forkId" class="wf-fork">
      <div class="wf-fork-heading">
        <strong>{{ fork.nodeName || fork.nodeId || `#${fork.forkId}` }}</strong>
        <n-tag size="small" :type="parallelTagType(fork.status)" :bordered="false">
          {{ parallelForkStatusLabel(fork.status) }}
        </n-tag>
        <span class="wf-meta">
          {{ t('workflow.detail.parallel.join', { count: fork.pendingArmCount ?? 0 }) }}
        </span>
      </div>
      <div v-for="arm in fork.arms" :key="`${fork.forkId}-${arm.armId}`" class="wf-arm">
        <span class="wf-arm-name">{{ armLabel(fork, arm) }}</span>
        <n-tag size="small" :type="parallelTagType(arm.status)" :bordered="false">
          {{ parallelArmStatusLabel(arm.status) }}
        </n-tag>
        <span v-if="arm.currentNodeId" class="wf-meta">
          {{ arm.currentNodeName || arm.currentNodeId }}
        </span>
        <span v-else class="wf-meta">{{ t('workflow.detail.parallel.emptyArm') }}</span>
        <span v-if="arm.reason" class="wf-meta">{{ arm.reason }}</span>
      </div>
    </div>
  </n-card>
</template>

<style scoped>
.wf-fork {
  display: grid;
  gap: 8px;
}
.wf-arm {
  padding: 8px 10px;
  border-radius: var(--radius-sm);
  background: var(--color-fill);
  font-size: var(--font-size-sm);
}
.wf-fork + .wf-fork {
  margin-top: 16px;
  padding-top: 16px;
  border-top: 1px solid var(--color-border);
}
.wf-fork-heading,
.wf-arm {
  display: flex;
  align-items: center;
  gap: 8px;
  flex-wrap: wrap;
}
.wf-arm-name {
  min-width: 96px;
  color: var(--color-text-primary);
}
.wf-meta {
  font-size: var(--font-size-xs);
  color: var(--color-text-tertiary);
}
</style>
