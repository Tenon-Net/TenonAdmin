<script setup lang="ts">
// 整棵工作流的唯一 mutation coordinator:clone → model helper → 一次性 emit。
import { computed } from 'vue'
import {
  addBranchArm,
  addParallelArm,
  cloneNode,
  createNode,
  findNode,
  insertAfter,
  insertIntoBranchArm,
  insertIntoParallelArm,
  removeBranchArm,
  removeParallelArm,
  removeNode,
} from '@/workflow/model'
import type { WfInsertableNodeType, WfModel, WfNode } from '@/workflow/schema'
import WfNodeChain from './WfNodeChain.vue'
import '../../wf-identity.css'

const props = defineProps<{
  model: WfModel
  selectedId?: string | null
  errorIds?: Set<string> | string[]
  errorMessages?: Record<string, string>
  readonly?: boolean
  visitedIds?: Set<string> | string[]
  currentIds?: Set<string> | string[]
  blockedIds?: Set<string> | string[]
  runtimeLines?: Record<string, string[]>
  runtimeInspectableIds?: Set<string> | string[]
  confirmRemoveNode?: (node: WfNode) => Promise<boolean> | boolean
  confirmRemoveArm?: (owner: WfNode, armId: string) => Promise<boolean> | boolean
}>()
const emit = defineEmits<{
  'update:model': [WfModel]
  select: [node: WfNode]
  inspect: [node: WfNode]
}>()

const errorSet = computed(() => {
  if (!props.errorIds) return new Set<string>()
  return props.errorIds instanceof Set ? props.errorIds : new Set(props.errorIds)
})

const visitedSet = computed(() => {
  if (!props.visitedIds) return new Set<string>()
  return props.visitedIds instanceof Set ? props.visitedIds : new Set(props.visitedIds)
})

const currentSet = computed(() => {
  if (!props.currentIds) return new Set<string>()
  return props.currentIds instanceof Set ? props.currentIds : new Set(props.currentIds)
})

const blockedSet = computed(() => {
  if (!props.blockedIds) return new Set<string>()
  return props.blockedIds instanceof Set ? props.blockedIds : new Set(props.blockedIds)
})

const runtimeInspectableSet = computed(() => {
  if (!props.runtimeInspectableIds) return new Set<string>()
  return props.runtimeInspectableIds instanceof Set
    ? props.runtimeInspectableIds
    : new Set(props.runtimeInspectableIds)
})

function bump(root: WfNode) {
  emit('update:model', { ...props.model, root })
}

function onSelect(nodeId: string) {
  if (props.readonly) return
  const node = findNode(props.model.root, nodeId)
  if (node) emit('select', node)
}

function onInspect(nodeId: string) {
  if (!props.readonly) return
  const node = findNode(props.model.root, nodeId)
  if (node) emit('inspect', node)
}

function onAddAfter(afterId: string, type: WfInsertableNodeType) {
  if (props.readonly) return
  const root = cloneNode(props.model.root)
  const node = createNode(type)
  if (!insertAfter(root, afterId, node)) return
  bump(root)
  emit('select', node)
}

function onAddAtArmHead(ownerId: string, armId: string, type: WfInsertableNodeType) {
  if (props.readonly) return
  const root = cloneNode(props.model.root)
  const node = createNode(type)
  if (!insertIntoBranchArm(root, ownerId, armId, node)
    && !insertIntoParallelArm(root, ownerId, armId, node)) return
  bump(root)
  emit('select', node)
}

async function onRemoveNode(nodeId: string) {
  if (props.readonly) return
  const target = findNode(props.model.root, nodeId)
  if (!target) return
  if (props.confirmRemoveNode && !(await props.confirmRemoveNode(target))) return
  const root = cloneNode(props.model.root)
  if (!removeNode(root, nodeId)) return
  bump(root)
}

function onAddArm(ownerId: string) {
  if (props.readonly) return
  const root = cloneNode(props.model.root)
  const owner = findNode(root, ownerId)
  if (!owner || (!addBranchArm(owner) && !addParallelArm(owner))) return
  bump(root)
}

async function onRemoveArm(ownerId: string, armId: string) {
  if (props.readonly) return
  const currentOwner = findNode(props.model.root, ownerId)
  if (!currentOwner) return
  if (props.confirmRemoveArm && !(await props.confirmRemoveArm(currentOwner, armId))) return
  const root = cloneNode(props.model.root)
  const owner = findNode(root, ownerId)
  if (!owner || (!removeBranchArm(owner, armId) && !removeParallelArm(owner, armId))) return
  bump(root)
}

function onRenameArm(ownerId: string, armId: string, name: string) {
  if (props.readonly) return
  const root = cloneNode(props.model.root)
  const owner = findNode(root, ownerId)
  const arms = owner?.type === 'branch' ? owner.conditions : owner?.type === 'parallel' ? owner.parallelArms : undefined
  const arm = arms?.find((item) => item.id === armId)
  if (!arm) return
  arm.name = name
  bump(root)
}
</script>

<template>
  <div class="wf-tree">
    <WfNodeChain
      :root="model.root"
      :selected-id="selectedId"
      :error-set="errorSet"
      :error-messages="errorMessages"
      :readonly="readonly"
      :visited-set="visitedSet"
      :current-set="currentSet"
      :blocked-set="blockedSet"
      :runtime-lines="runtimeLines"
      :runtime-inspectable-ids="runtimeInspectableSet"
      allow-parallel
      terminal
      @select="onSelect"
      @add-after="onAddAfter"
      @add-at-arm-head="onAddAtArmHead"
      @remove-node="onRemoveNode"
      @add-arm="onAddArm"
      @remove-arm="onRemoveArm"
      @rename-arm="onRenameArm"
      @inspect="onInspect"
    />
  </div>
</template>

<style scoped>
.wf-tree {
  display: inline-flex;
  flex-direction: column;
  align-items: center;
  min-width: min-content;
  padding: 28px 48px 64px;
}
</style>
