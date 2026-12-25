<script setup lang="ts">
/**
 * 审批实例详情:进度时间线 + 意见 + formComponent 挂载点 + 办理/发起人动词。
 * 约定式路由:views/workflow/instance/detail.vue → /workflow/instance/:id/detail。
 */
import { allowsWfAction } from '@/workflow/schema'
import { computed, onMounted, ref, shallowRef, useTemplateRef, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import {
  NAlert,
  NButton,
  NCard,
  NDescriptions,
  NDescriptionsItem,
  NDropdown,
  NModal,
  NResult,
  NTag,
  useMessage,
} from 'naive-ui'
import { useI18n } from 'vue-i18n'
import DetailPage from '@/components/DetailPage/index.vue'
import { useTabTitle } from '@/composables/useTabTitle'
import { useTabsStore } from '@/stores/tabs'
import { useAuthStore } from '@/stores/auth'
import { useUserStore } from '@/stores/user'
import { wfInstanceApi, wfMobileShareApi } from '@/api'
import { translateError } from '@/utils/error'
import type {
  WfCurrentTask,
  WfHistoryItem,
  WfHisTask,
  WfInstanceDetail,
  WfInstanceStatus,
  WfPastTask,
  WfTaskAction,
  WfTodoItem,
} from '@/types/workflow'
import type { WfButtonLabels, WfFormFieldPerm, WfFormSchema } from '@/workflow/schema'
import { projectWfRuntimeModel } from '@/workflow/formSchema'
import { findNode } from '@/workflow/model'
import {
  displayedInstanceStatusKey,
  displayedInstanceStatusTagType,
  formatWorkflowDateTime,
  taskActionKey,
} from '@/workflow/statusLabels'
import { canResubmitInstance } from '@/workflow/resubmit'
import { mergeWfFormPermissions, observerHiddenFields } from '@/workflow/formRuntime'
import { normalizeWfId, wfIdEquals, type WfId } from '@/workflow/id'
import { ACTOR_STATUS, approvalRounds, countersignProgress, participantGroups, participantHistory } from '@/workflow/approvalProgress'
import WfFormMount from '../components/WfFormMount.vue'
import WfNodeTree from '../definition/components/WfNodeTree.vue'
import WfApprovalProgress from './components/WfApprovalProgress.vue'
import WfEventTimelineCard from './components/WfEventTimelineCard.vue'
import WfInstanceTimelineCard from './components/WfInstanceTimelineCard.vue'
import WfParallelForksCard from './components/WfParallelForksCard.vue'
import WfTaskActionModal from './components/WfTaskActionModal.vue'
import WfAdminActionModal, { type WfAdminInterventionKind } from '../monitor/WfAdminActionModal.vue'
import type { WfInstanceActionKind } from './components/actionTypes'

const props = defineProps<{ id?: number | string }>()
const emit = defineEmits<{ back: [] }>()

const { t } = useI18n()
const route = useRoute()
const router = useRouter()
const message = useMessage()
const setTabTitle = useTabTitle()
const tabs = useTabsStore()

const isInline = computed(() => props.id != null)
const uid = computed(() => normalizeWfId(props.id ?? route.params.id))

const user = useUserStore()
const auth = useAuthStore()
const loading = shallowRef(false)
const loadError = shallowRef<string | null>(null)
let loadSeq = 0
const detail = ref<WfInstanceDetail | null>(null)
const history = ref<WfHistoryItem[]>([])
const formVariablesJson = shallowRef<string | null>(null)
const formRuntime = useTemplateRef<{ validate: () => boolean }>('formRuntime')
const actionModal = useTemplateRef<InstanceType<typeof WfTaskActionModal>>('actionModal')
const adminModal = useTemplateRef<InstanceType<typeof WfAdminActionModal>>('adminModal')
const mobileHostEnabled = shallowRef(false)
const sendingMobileShare = shallowRef(false)

onMounted(async () => {
  const pref = await wfMobileShareApi.getPreference().catch(() => null)
  mobileHostEnabled.value = Boolean(pref?.hostEnabled)
})

const replayModel = computed(() => projectWfRuntimeModel(detail.value?.model))

const visitedIds = computed(() => detail.value?.visitedNodeIds ?? [])
const currentIds = computed(() => detail.value?.currentNodeIds ?? [])
const currentTasks = computed<WfCurrentTask[]>(() => detail.value?.currentTasks ?? [])
const pastTasks = computed<WfPastTask[]>(() => detail.value?.pastTasks ?? [])
const myPendingTasks = computed<WfTodoItem[]>(() => {
  if (detail.value?.myPendingTasks?.length) return detail.value.myPendingTasks as WfTodoItem[]
  return detail.value?.myPendingTask ? [detail.value.myPendingTask as WfTodoItem] : []
})
const selectedPendingTask = computed(() => myPendingTasks.value[0])

const isStarter = computed(() => {
  const starter = detail.value?.starterUserId
  const me = user.userInfo?.userId
  if (starter == null) return false
  if (me == null) return true
  return sameUser(starter, me)
})

function sameUser(left: number | string | null | undefined, right: number | string | null | undefined) {
  if (left == null || right == null || left === '' || right === '') return false
  return wfIdEquals(left, right)
}

const isRunning = computed(() => Number(detail.value?.status) === 1)

const hasApproveHistory = computed(() =>
  (detail.value?.hisTasks ?? []).some((item) => Number(item.action) === 1),
)

const currentNodeId = computed(() =>
  selectedPendingTask.value?.nodeId
  ?? detail.value?.currentNodeIds?.[0]
  ?? '',
)

const currentNode = computed(() => {
  const model = replayModel.value
  if (!model || !currentNodeId.value) return null
  return findNode(model.root, currentNodeId.value)
})

const formSchema = computed<WfFormSchema | null>(() => {
  return replayModel.value?.formSchema ?? null
})

const formMountPath = computed(() => detail.value?.formComponent ?? detail.value?.model?.formComponent ?? null)

const formMode = computed(() => selectedPendingTask.value ? 'approve' as const : 'view' as const)

const formPermissions = computed<WfFormFieldPerm[] | null>(() => {
  const model = replayModel.value
  if (!model) return null
  const ownNodeIds = myPendingTasks.value.length > 0
    ? myPendingTasks.value.map((task) => task.nodeId).filter((id): id is string => Boolean(id))
    : (detail.value?.hisTasks ?? [])
        .filter((task) => sameUser(task.userId, user.userInfo?.userId))
        .map((task) => task.nodeId)
        .filter((id): id is string => Boolean(id))
  if (ownNodeIds.length > 0) {
    const permissions = ownNodeIds
      .map((id) => findNode(model.root, id))
      .filter((node) => node?.type === 'approval')
      .flatMap((node) => node?.props?.formPerms ?? [])
    // 空权限表表示节点没有授予任何可编辑字段,不能退回「全部可改」。
    return mergeWfFormPermissions(permissions)
  }
  // 阻断节点没有办理人,不能用它的隐藏权限把已提交的金额/事由抠掉。
  const blockedIds = new Set(detail.value?.blockedNodeIds ?? [])
  const visibleNodeIds = (ids: readonly string[] | null | undefined) =>
    (ids ?? []).filter((nodeId) => !blockedIds.has(nodeId))
  const openCurrentIds = visibleNodeIds(detail.value?.currentNodeIds)
  const candidateIds = openCurrentIds.length > 0 ? openCurrentIds : visibleNodeIds(detail.value?.visitedNodeIds)
  const hidden = observerHiddenFields(
    candidateIds.map((id) => findNode(model.root, id)),
    model.formSchema?.fields.map((field) => field.key) ?? [],
  )
  return hidden.length ? hidden : null
})

const buttonLabels = computed<WfButtonLabels>(() => currentNode.value?.props?.buttonLabels ?? {})

const canUrge = computed(() =>
  isStarter.value && isRunning.value && currentTasks.value.length > 0,
)

const canSendMobileShare = computed(() => {
  if (!mobileHostEnabled.value || !isRunning.value || currentTasks.value.length === 0) return false
  const canInvoke = isStarter.value
    || myPendingTasks.value.length > 0
    || auth.hasPerm('POST:/api/v1/workflow/mobile-share/send')
    || auth.hasPerm('GET:/api/v1/workflow/instance/monitor')
  if (!canInvoke) return false
  const root = replayModel.value?.root
  return currentTasks.value.some((task) => {
    if (!root || !task.nodeId) return true
    const node = findNode(root, task.nodeId)
    return node?.props?.allowMobileApproval !== false
  })
})

async function sendMobileShare() {
  if (uid.value == null) return
  sendingMobileShare.value = true
  try {
    const res = await wfMobileShareApi.send({ instanceId: uid.value })
    message.success(t('workflow.detail.sendMobileShareOk', {
      recipients: (res.maskedRecipients ?? []).join('、'),
    }))
  } catch (e) {
    message.error(translateError(e))
  } finally {
    sendingMobileShare.value = false
  }
}

const allowed = (action: WfInstanceActionKind) => allowsWfAction(detail.value?.model, action)
const canCancel = computed(() => allowed('cancel') && isStarter.value && isRunning.value && !hasApproveHistory.value)

const awaitingResubmit = computed(() => canResubmitInstance({
  isStarter: isStarter.value,
  isRunning: isRunning.value,
  currentTasks: currentTasks.value,
  pendingTasks: myPendingTasks.value,
  history: history.value,
  forks: detail.value?.parallelForks ?? [],
}))

const canResubmit = computed(() => awaitingResubmit.value && allowed('resubmit'))

const canTakeBack = computed(() => {
  return isRunning.value
    && normalizeWfId(detail.value?.myTakeBackTaskId) != null
    && normalizeWfId(user.userInfo?.userId) != null
})

function btnText(kind: keyof WfButtonLabels, fallbackKey: string) {
  const custom = buttonLabels.value[kind]?.trim()
  return custom || t(fallbackKey)
}

/** 同意、拒绝、退回留在外面;转办、委托、加签、减签和催办收进「更多」。 */
const moreActions = computed(() => {
  if (!myPendingTasks.value.length) return []
  const items: { key: WfInstanceActionKind; label: string }[] = [
    { key: 'transfer', label: btnText('transfer', 'workflow.detail.transfer') },
    { key: 'delegate', label: btnText('delegate', 'workflow.detail.delegate') },
  ]
  if (auth.hasPerm('POST:/api/v1/workflow/task/add-sign')) {
    items.push({ key: 'addSign', label: t('workflow.detail.addSign') })
  }
  if (auth.hasPerm('POST:/api/v1/workflow/task/remove-sign')) {
    items.push({ key: 'removeSign', label: t('workflow.detail.removeSign') })
  }
  if (canUrge.value) items.push({ key: 'urge', label: btnText('urge', 'workflow.detail.urge') })
  return items.filter(item => allowed(item.key))
})

function onMoreAction(key: string) {
  openAction(key as WfInstanceActionKind)
}

const returnedToStarter = computed(() => Boolean(detail.value?.returnedToStarter))

const canViewEventTimeline = computed(() => auth.hasPerm('GET:/api/v1/workflow/instance/monitor'))

const adminActions = computed(() => {
  if (!isRunning.value) return []
  const items: { key: WfAdminInterventionKind; label: string }[] = []
  if (!returnedToStarter.value && auth.hasPerm('POST:/api/v1/workflow/instance/force-transfer')) {
    items.push({ key: 'transfer', label: t('workflow.monitor.forceTransfer') })
  }
  if (!returnedToStarter.value && auth.hasPerm('POST:/api/v1/workflow/instance/skip')) {
    items.push({ key: 'skip', label: t('workflow.monitor.skip') })
  }
  if (
    !returnedToStarter.value
    && detail.value?.model?.allowDirectResubmit !== false
    && auth.hasPerm('POST:/api/v1/workflow/instance/force-return')
  ) {
    items.push({ key: 'forceReturn', label: t('workflow.monitor.forceReturn') })
  }
  if (auth.hasPerm('POST:/api/v1/workflow/instance/terminate')) {
    items.push({ key: 'terminate', label: t('workflow.monitor.terminate') })
  }
  return items
})

function onAdminAction(key: string) {
  adminModal.value?.open(key as WfAdminInterventionKind, uid.value, detail.value)
}

const title = computed(() => detail.value?.definitionName || t('workflow.detail.title'))

const starterLabel = computed(() => {
  const name = detail.value?.starterName?.trim()
  if (name) return name
  return userFallback(detail.value?.starterUserId) || '—'
})

const blockedNodeNames = computed(() => {
  const root = projectWfRuntimeModel(detail.value?.model)?.root
  return (detail.value?.blockedNodeIds ?? [])
    .map((id) => (root ? findNode(root, id)?.name : '') || id)
    .join('、')
})

const currentNodeSummary = computed(() => {
  if (currentTasks.value.length === 0) {
    const root = projectWfRuntimeModel(detail.value?.model)?.root
    return (detail.value?.currentNodeIds ?? [])
      .map((id) => (root ? findNode(root, id)?.name : '') || id)
      .filter(Boolean)
      .join('；')
  }
  return currentTasks.value.map((task) => {
    const node = task.nodeName || task.nodeId || t('workflow.detail.parallel.unknown')
    const pending = (task.participants ?? [])
      .filter((person) => Number(person.status) === ACTOR_STATUS.pending)
      .map((person) => userFallback(person.userId, person.displayName))
    return pending.length
      ? `${node}：${pending.join('、')}`
      : node
  }).join('；')
})

const approvalDetailShow = shallowRef(false)
const approvalDetailNodeId = shallowRef('')
const approvalDetailNodeName = shallowRef('')

const approvalDetailRounds = computed(() => approvalRounds(
  approvalDetailNodeId.value,
  currentTasks.value,
  pastTasks.value,
  detail.value?.hisTasks ?? [],
))

function participantNames(items: NonNullable<WfCurrentTask['participants']>) {
  const names = items.map((item) => userFallback(item.userId, item.displayName))
  if (names.length <= 2) return names.join('、')
  return t('workflow.detail.approvalProgress.morePeople', {
    names: names.slice(0, 2).join('、'),
    count: names.length - 2,
  })
}

const runtimeInspectableIds = computed(() => new Set([
  ...currentTasks.value.map((task) => task.nodeId),
  ...pastTasks.value.map((task) => task.nodeId),
  ...(detail.value?.hisTasks ?? []).map((item) => item.nodeId),
].filter((id): id is string => Boolean(id))))

const runtimeLines = computed<Record<string, string[]>>(() => {
  const result: Record<string, string[]> = {}
  for (const nodeId of runtimeInspectableIds.value) {
    const rounds = approvalRounds(nodeId, currentTasks.value, pastTasks.value, detail.value?.hisTasks ?? [])
    const current = rounds.filter((round) => round.current)
    const visible = current.length ? current : rounds.slice(0, 1)
    const coveredActors = new Set(visible.flatMap((round) => round.participants
      .filter((person) => participantHistory(round, person))
      .map((person) => String(person.actorId))))
    const people = visible.flatMap((round) => round.participants.filter((person) => {
      const status = Number(person.status)
      return status === ACTOR_STATUS.pending
        || status === ACTOR_STATUS.waiting
        || !coveredActors.has(String(person.actorId))
    }))
    const groups = participantGroups(people, current.length > 0)
    const lines: string[] = []
    const handled = visible.flatMap((round) => round.history.map((item) => `${operatorText(item) || t('workflow.detail.approvalProgress.system')} ${actionLabel(item.action)}`))
    const handledWithoutHistory = visible.flatMap((round) => participantGroups(round.participants, round.current).done
      .filter((person) => !coveredActors.has(String(person.actorId)))
      .map((person) => `${userFallback(person.userId, person.displayName)} ${t('workflow.detail.approvalProgress.status.done')}`))
    handled.push(...handledWithoutHistory)
    if (handled.length) lines.push(handled.length <= 2
      ? handled.join('、')
      : t('workflow.detail.approvalProgress.morePeople', { names: handled.slice(0, 2).join('、'), count: handled.length - 2 }))
    if (groups.pending.length) lines.push(`${t('workflow.detail.approvalProgress.status.pending')}：${participantNames(groups.pending)}`)
    if (groups.waiting.length) lines.push(`${t('workflow.detail.approvalProgress.status.waiting')}：${participantNames(groups.waiting)}`)
    if (groups.skipped.length) lines.push(`${t('workflow.detail.approvalProgress.status.skipped')}：${participantNames(groups.skipped)}`)
    if (!lines.length && visible.some((round) => round.history.length)) {
      const actions = visible.flatMap((round) => round.history).slice(-2)
      lines.push(...actions.map((item) => `${operatorText(item) || t('workflow.detail.approvalProgress.system')} · ${actionLabel(item.action)}`))
    }
    const ratioLines = current.flatMap((round) => {
      const ratio = countersignProgress(round)
      return ratio ? [t('workflow.detail.approvalProgress.ratio', ratio)] : []
    })
    if (ratioLines.length) lines.unshift(...ratioLines)
    result[nodeId] = lines.length ? lines : [t('workflow.detail.approvalProgress.noParticipants')]
  }
  return result
})

function openApprovalDetail(node: { id: string; name?: string | null }) {
  approvalDetailNodeId.value = node.id
  approvalDetailNodeName.value = node.name?.trim() || t('workflow.node.approval')
  approvalDetailShow.value = true
}

const latestHisTask = computed(() => {
  const items = detail.value?.hisTasks ?? []
  return items.length ? items[items.length - 1] : null
})

const returnNotice = computed(() => {
  const action = Number(latestHisTask.value?.action)
  return action === 4 || action === 15 ? latestHisTask.value : null
})

const returnTargetLabel = computed(() => {
  if (!returnNotice.value) return ''
  for (let i = history.value.length - 1; i >= 0; i -= 1) {
    const item = history.value[i]
    if (!item || Number(item.eventType) !== 14 || !item.payloadJson) continue
    try {
      const payload = JSON.parse(item.payloadJson) as { targetNodeId?: unknown }
      if (typeof payload.targetNodeId !== 'string' || !payload.targetNodeId) return ''
      const model = replayModel.value
      const node = model ? findNode(model.root, payload.targetNodeId) : null
      return node?.name?.trim() || payload.targetNodeId
    } catch {
      return ''
    }
  }
  return ''
})

const canRetryLoad = computed(() => uid.value != null)

function statusLabel(row: { status?: WfInstanceStatus; returnedToStarter?: boolean; blockedNodeIds?: string[]; hasPendingTask?: boolean } | undefined): string {
  return t(`workflow.status.${displayedInstanceStatusKey(row)}`)
}

const statusType = displayedInstanceStatusTagType

function actionLabel(a: WfTaskAction | undefined): string {
  return t(`workflow.action.${taskActionKey(a)}`, String(a ?? ''))
}

const formatTime = formatWorkflowDateTime

function nodeTitle(nodeId?: string | null, nodeName?: string | null) {
  const named = nodeName?.trim()
  if (named) return named
  const root = replayModel.value?.root
  const fromModel = nodeId && root ? findNode(root, nodeId)?.name?.trim() : ''
  return fromModel || t('workflow.detail.parallel.unknown')
}

function userFallback(id?: number | string | null, name?: string | null) {
  const n = name?.trim()
  if (n) return n
  if (id == null || id === '') return ''
  return t('workflow.detail.userFallback', { id })
}

function operatorText(item: WfHisTask) {
  if (Number(item.action) === 11) return t('workflow.detail.approvalProgress.system')
  const operator = userFallback(item.userId, item.operatorName)
  return item.isAutomatic
    ? t('workflow.detail.approvalProgress.automaticActor', { name: operator })
    : operator
}

type VarPair = { key: string; value: string }

const variableRows = computed((): VarPair[] => {
  const json = formVariablesJson.value
  if (!json?.trim()) return []
  try {
    const parsed = JSON.parse(json) as unknown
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
})

async function load(id: WfId | null) {
  const seq = ++loadSeq
  if (id == null) {
    detail.value = null
    history.value = []
    loadError.value = t('workflow.detail.loadInvalid')
    loading.value = false
    return
  }
  loading.value = true
  loadError.value = null
  try {
    const [loaded, loadedHistory] = await Promise.all([
      wfInstanceApi.get(id),
      wfInstanceApi.history(id),
    ])
    if (seq !== loadSeq) return
    detail.value = loaded
    history.value = loadedHistory
    formVariablesJson.value = detail.value.variablesJson ?? null
    if (!isInline.value) setTabTitle(detail.value.definitionName || t('workflow.detail.title'))
  } catch (e) {
    if (seq !== loadSeq) return
    const text = translateError(e)
    message.error(text)
    detail.value = null
    history.value = []
    loadError.value = text
  } finally {
    if (seq === loadSeq) loading.value = false
  }
}

watch(uid, (id) => {
  void load(id)
}, { immediate: true })

const FALLBACK_BACK_PATH = '/workflow/todo'
const DISALLOWED_BACK_ROUTES = new Set(['not-found', 'login', 'initialization-error'])

function hasControlChar(value: string): boolean {
  for (let i = 0; i < value.length; i += 1) {
    const code = value.charCodeAt(i)
    if (code <= 0x1f || code === 0x7f) return true
  }
  return false
}

/** 允许安全的站内来源路径（支持携带 query）；拒绝外链、控制字符、受限/未匹配路由及自身路径。 */
function listPathFromQuery(): string {
  const from = route.query?.from
  if (
    typeof from !== 'string'
    || !from.startsWith('/')
    || from.startsWith('//')
    || from.includes('://')
    || from.includes('\\')
    || hasControlChar(from)
  ) {
    return FALLBACK_BACK_PATH
  }
  try {
    const resolved = router.resolve(from)
    const routeName = typeof resolved.name === 'string' ? resolved.name : ''
    if (
      resolved.matched.length === 0
      || DISALLOWED_BACK_ROUTES.has(routeName)
      || resolved.path === route.path
    ) {
      return FALLBACK_BACK_PATH
    }
    return from
  } catch {
    return FALLBACK_BACK_PATH
  }
}

function onBack() {
  if (isInline.value) {
    emit('back')
    return
  }
  const currentPath = route.path
  const target = listPathFromQuery()
  if (target === currentPath) return
  void router.push(target).then((failure) => {
    if (!failure) tabs.removeTab(currentPath)
  })
}

function openAction(kind: WfInstanceActionKind) {
  actionModal.value?.open(kind)
}
</script>

<template>
  <DetailPage :title="title" :loading="loading" @back="onBack">
    <template v-if="detail && (myPendingTasks.length || canUrge || canCancel || canResubmit || canTakeBack || canSendMobileShare || adminActions.length)" #actions>
      <div class="wf-action-bar">
        <n-button v-if="myPendingTasks.length" type="primary" @click="openAction('approve')">
          {{ btnText('approve', 'workflow.detail.approve') }}
        </n-button>
        <n-button v-if="myPendingTasks.length" type="error" @click="openAction('reject')">
          {{ btnText('reject', 'workflow.detail.reject') }}
        </n-button>
        <n-button v-if="myPendingTasks.length && allowed('return')" @click="openAction('return')">
          {{ btnText('return', 'workflow.detail.return') }}
        </n-button>
        <n-dropdown v-if="moreActions.length" trigger="click" :options="moreActions" @select="onMoreAction">
          <n-button>{{ t('common.more') }}</n-button>
        </n-dropdown>
        <n-button v-if="canTakeBack" v-auth="'POST:/api/v1/workflow/task/take-back'" @click="openAction('takeBack')">
          {{ t('workflow.detail.takeBack') }}
        </n-button>
        <n-button v-if="canUrge && !myPendingTasks.length" @click="openAction('urge')">
          {{ btnText('urge', 'workflow.detail.urge') }}
        </n-button>
        <n-button v-if="canSendMobileShare" :loading="sendingMobileShare" @click="sendMobileShare">
          {{ t('workflow.detail.sendMobileShare') }}
        </n-button>
        <n-button v-if="canCancel" @click="openAction('cancel')">
          {{ t('workflow.detail.cancel') }}
        </n-button>
        <n-button v-if="canResubmit" type="primary" @click="openAction('resubmit')">
          {{ t('workflow.detail.resubmit') }}
        </n-button>
        <n-dropdown v-if="adminActions.length" trigger="click" :options="adminActions" @select="onAdminAction">
          <n-button>{{ t('workflow.monitor.adminActions') }}</n-button>
        </n-dropdown>
      </div>
    </template>

    <n-result
      v-if="!detail && loadError && !loading"
      status="error"
      :title="t('workflow.detail.loadFailed')"
      :description="loadError"
    >
      <template #footer>
        <n-button v-if="canRetryLoad" type="primary" @click="load(uid)">{{ t('workflow.detail.retry') }}</n-button>
      </template>
    </n-result>

    <template v-if="detail">
      <n-alert v-if="detail.returnedToStarter" type="warning" :bordered="false">
        {{ t('workflow.detail.returnedHint') }}
      </n-alert>
      <n-alert v-else-if="detail.blockedNodeIds?.length" type="warning" :bordered="false">
        {{ t('workflow.detail.blockedHint', { name: blockedNodeNames }) }}
      </n-alert>

      <n-alert v-if="returnNotice" type="warning" :bordered="false" :title="t('workflow.detail.returnReason')">
        {{ returnNotice.comment?.trim() || t('workflow.detail.returnReasonEmpty') }}
        <div v-if="returnTargetLabel">{{ t('workflow.detail.returnTo', { name: returnTargetLabel }) }}</div>
      </n-alert>

      <n-card size="small" :bordered="false" :title="t('workflow.detail.summary')">
        <n-descriptions label-placement="left" :column="2" size="small">
          <n-descriptions-item :label="t('workflow.detail.definition')">
            {{ detail.definitionName }}
            <span v-if="detail.version"> (v{{ detail.version }})</span>
          </n-descriptions-item>
          <n-descriptions-item :label="t('workflow.detail.starter')">
            {{ starterLabel }}
          </n-descriptions-item>
          <n-descriptions-item :label="t('common.status')">
            <n-tag size="small" :type="statusType(detail)" :bordered="false">
              {{ statusLabel(detail) }}
            </n-tag>
          </n-descriptions-item>
          <n-descriptions-item v-if="currentNodeSummary" :label="t('workflow.detail.currentNode')">
            {{ currentNodeSummary }}
          </n-descriptions-item>
          <n-descriptions-item :label="t('workflow.detail.businessKey')">
            {{ detail.businessKey || '—' }}
          </n-descriptions-item>
          <n-descriptions-item :label="t('workflow.detail.createTime')">
            {{ formatTime(detail.createTime) }}
          </n-descriptions-item>
        </n-descriptions>
        <dl v-if="variableRows.length && !formSchema" class="wf-vars">
          <div v-for="(row, i) in variableRows" :key="row.key || i" class="wf-var-row">
            <dt>{{ row.key || t('workflow.detail.variables') }}</dt>
            <dd>{{ row.value }}</dd>
          </div>
        </dl>
      </n-card>

      <n-card
        v-if="replayModel"
        size="small"
        :bordered="false"
        :title="t('workflow.detail.replay')"
        style="margin-top: 12px"
      >
        <div class="wf-replay">
          <WfNodeTree
            :model="replayModel"
            readonly
            :visited-ids="visitedIds"
            :current-ids="currentIds"
            :blocked-ids="detail.blockedNodeIds ?? []"
            :runtime-lines="runtimeLines"
            :runtime-inspectable-ids="runtimeInspectableIds"
            @inspect="openApprovalDetail"
          />
        </div>
      </n-card>

      <WfParallelForksCard v-if="detail.parallelForks?.length" :forks="detail.parallelForks" :model="replayModel" />

      <n-card
        v-if="formMountPath || formSchema"
        size="small"
        :bordered="false"
        :title="t('workflow.detail.form')"
        style="margin-top: 12px"
      >
        <WfFormMount
          ref="formRuntime"
          :form-component="formMountPath"
          :form-schema="formSchema"
          :mode="formMode"
          :permissions="formPermissions"
          :definition-id="detail.definitionId ?? undefined"
          :instance-id="detail.id ?? undefined"
          :business-key="detail.businessKey"
          :variables-json="formVariablesJson"
          :status="detail.status"
          @variables-change="formVariablesJson = $event"
        />
      </n-card>

      <WfInstanceTimelineCard
        :his-tasks="detail.hisTasks ?? []"
        :resolve-node-title="nodeTitle"
      />

      <WfEventTimelineCard
        v-if="canViewEventTimeline"
        :history="history"
        :resolve-node-title="nodeTitle"
      />
    </template>

    <n-modal
      v-model:show="approvalDetailShow"
      preset="card"
      :title="t('workflow.detail.approvalProgress.title', { name: approvalDetailNodeName })"
      style="width: min(680px, calc(100vw - 32px))"
      data-testid="wf-approval-progress-modal"
    >
      <WfApprovalProgress :rounds="approvalDetailRounds" />
    </n-modal>

    <WfTaskActionModal
      v-if="detail && uid != null"
      ref="actionModal"
      :instance-id="uid"
      :detail="detail"
      :pending-tasks="myPendingTasks"
      :current-tasks="currentTasks"
      :form-component="formMountPath"
      :form-schema="formSchema"
      :variables-json="formVariablesJson"
      :validate-current-form="() => formRuntime?.validate() ?? true"
      @completed="load(uid)"
    />
    <WfAdminActionModal
      v-if="detail && uid != null"
      ref="adminModal"
      @completed="load(uid)"
    />
  </DetailPage>
</template>

<style scoped>
.wf-action-bar {
  display: flex;
  flex-wrap: wrap;
  gap: 8px;
}
.wf-vars {
  margin: 12px 0 0;
  padding: 10px 12px;
  border-radius: var(--radius-md);
  background: var(--color-fill);
  display: grid;
  gap: 6px;
}
.wf-var-row {
  display: grid;
  grid-template-columns: minmax(72px, 140px) 1fr;
  gap: 12px;
  font-size: var(--font-size-sm);
  line-height: var(--line-height-sm);
}
.wf-var-row dt {
  margin: 0;
  color: var(--color-text-tertiary);
}
.wf-var-row dd {
  margin: 0;
  color: var(--color-text-primary);
  word-break: break-all;
}
.wf-replay {
  overflow: auto;
}
@media (max-width: 640px) {
  :deep(.n-descriptions-table-row) {
    display: flex;
    flex-direction: column;
  }
}
</style>
