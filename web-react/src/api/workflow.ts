/** 工作流 API：路径与协议 DTO 均来自真实后端生成的 schema.d.ts。 */
import { client } from './client'
import { ApiError, pageParams, toPage, unwrap } from './index'
import type {
  WfAiDecisionAudit,
  WfDefinitionDetail,
  WfDefinitionIdInput,
  WfDefinitionInput,
  WfDefinitionRow,
  WfDefinitionVersion,
  WfDoneItem,
  WfEngineResult,
  WfInstanceDetail,
  WfInstanceCancelInput,
  WfInstanceResubmitInput,
  WfHistoryItem,
  WfInstanceListItem,
  WfMobileDecideInput,
  WfMobileEnvelope,
  WfMobileShareItem,
  WfMobileShareSendInput,
  WfMobileShareSendResult,
  WfMobileShareStatus,
  WfMobileUnlockResult,
  WfMobileUserPref,
  WfOutboxItem,
  WfOutboxStatus,
  WfStartableDefinition,
  WfStartableDefinitionDetail,
  WfStartInput,
  WfTaskActionInput,
  WfTodoItem,
  WfCcItem,
  WfDelegationRule,
  WfDelegationRuleInput,
  WfParticipantCandidate,
} from '@/types/workflow'
import { workflowPathId, type WfId } from '@/workflow/id'

export const wfDefinitionApi = {
  page: (params: {
    page: number
    pageSize: number
    name?: string
    groupName?: string
    status?: number
  }) =>
    client
      .GET('/api/v1/workflow/definition/page', {
        params: {
          query: {
            ...pageParams(params),
            Name: params.name,
            GroupName: params.groupName,
            Status: params.status,
          },
        },
      })
      .then((r) => toPage<WfDefinitionRow>(r)),

  get: (id: WfId) =>
    client
      .GET('/api/v1/workflow/definition/{id}', { params: { path: { id: workflowPathId(id) } } })
      .then((r) => unwrap<WfDefinitionDetail>(r)),

  versions: (id: WfId) =>
    client
      .GET('/api/v1/workflow/definition/versions/{id}', { params: { path: { id: workflowPathId(id) } } })
      .then((r) => unwrap<WfDefinitionVersion[]>(r)),

  add: (body: WfDefinitionInput) =>
    client
      .POST('/api/v1/workflow/definition/add', { body })
      .then((r) => unwrap<number | string>(r)),

  update: (body: WfDefinitionInput) =>
    client
      .POST('/api/v1/workflow/definition/update', { body })
      .then((r) => unwrap<boolean>(r)),

  publish: (id: WfId) =>
    client
      .POST('/api/v1/workflow/definition/publish', { body: { id: workflowPathId(id) } satisfies WfDefinitionIdInput })
      .then((r) => unwrap<number | string>(r)),

  disable: (id: WfId) =>
    client
      .POST('/api/v1/workflow/definition/disable', { body: { id: workflowPathId(id) } satisfies WfDefinitionIdInput })
      .then((r) => unwrap<boolean>(r)),

  remove: (id: WfId) =>
    client
      .DELETE('/api/v1/workflow/definition/{id}', { params: { path: { id: workflowPathId(id) } } })
      .then((r) => unwrap<boolean>(r)),
}

export const wfInstanceApi = {
  startable: () =>
    client
      .GET('/api/v1/workflow/instance/startable', {})
      .then((r) => unwrap<WfStartableDefinition[]>(r)),

  startableDetail: (id: WfId) =>
    client
      .GET('/api/v1/workflow/instance/startable/{id}', { params: { path: { id: workflowPathId(id) } } })
      .then((r) => unwrap<WfStartableDefinitionDetail>(r)),

  start: (body: WfStartInput) =>
    client
      .POST('/api/v1/workflow/instance/start', { body })
      .then((r) => unwrap<WfEngineResult>(r)),

  get: (id: WfId) =>
    client
      .GET('/api/v1/workflow/instance/{id}', { params: { path: { id: workflowPathId(id) } } })
      .then((r) => unwrap<WfInstanceDetail>(r)),

  history: (id: WfId) =>
    client
      .GET('/api/v1/workflow/instance/history/{id}', { params: { path: { id: workflowPathId(id) } } })
      .then((r) => unwrap<WfHistoryItem[]>(r)),

  aiDecisions: (id: WfId) =>
    client
      .GET('/api/v1/workflow/instance/ai-decisions/{id}', { params: { path: { id: workflowPathId(id) } } })
      .then((r) => unwrap<WfAiDecisionAudit[]>(r)),

  page: (params: {
    page: number
    pageSize: number
    status?: number
    definitionId?: WfId
    businessKey?: string
  }) =>
    client
      .GET('/api/v1/workflow/instance/page', {
        params: {
          query: {
            ...pageParams(params),
            Status: params.status,
            DefinitionId: params.definitionId,
            BusinessKey: params.businessKey,
          },
        },
      })
      .then((r) => toPage<WfInstanceListItem>(r)),

  monitor: (params: {
    page: number
    pageSize: number
    status?: number
    definitionId?: WfId
    businessKey?: string
    starterUserId?: WfId
    actorUserId?: WfId
    ccUserId?: WfId
  }) =>
    client
      .GET('/api/v1/workflow/instance/monitor', {
        params: {
          query: {
            ...pageParams(params),
            Status: params.status,
            DefinitionId: params.definitionId,
            BusinessKey: params.businessKey,
            StarterUserId: params.starterUserId,
            ActorUserId: params.actorUserId,
            CcUserId: params.ccUserId,
          },
        },
      })
      .then((r) => toPage<WfInstanceListItem>(r)),

  forceTransfer: (body: {
    instanceId: WfId
    toUserId: WfId
    reason: string
    nodeId?: string | null
    requestId?: string | null
  }) =>
    client
      .POST('/api/v1/workflow/instance/force-transfer', { body })
      .then((r) => unwrap<WfEngineResult>(r)),

  terminate: (body: { instanceId: WfId; reason: string; requestId?: string | null }) =>
    client
      .POST('/api/v1/workflow/instance/terminate', { body })
      .then((r) => unwrap<WfEngineResult>(r)),

  skip: (body: { instanceId: WfId; reason: string; nodeId?: string | null; requestId?: string | null }) =>
    client
      .POST('/api/v1/workflow/instance/skip', { body })
      .then((r) => unwrap<WfEngineResult>(r)),

  forceReturn: (body: {
    instanceId: WfId
    reason: string
    targetNodeId?: string | null
    requestId?: string | null
  }) =>
    client
      .POST('/api/v1/workflow/instance/force-return', { body })
      .then((r) => unwrap<WfEngineResult>(r)),

  cancel: (body: WfInstanceCancelInput) =>
    client
      .POST('/api/v1/workflow/instance/cancel', { body })
      .then((r) => unwrap<WfEngineResult>(r)),

  resubmit: (body: WfInstanceResubmitInput) =>
    client
      .POST('/api/v1/workflow/instance/resubmit', { body })
      .then((r) => unwrap<WfEngineResult>(r)),
}

export const wfTaskApi = {
  todo: (params: { page: number; pageSize: number; definitionId?: WfId; businessKey?: string }) =>
    client
      .GET('/api/v1/workflow/task/todo', {
        params: {
          query: {
            ...pageParams(params),
            DefinitionId: params.definitionId,
            BusinessKey: params.businessKey,
          },
        },
      })
      .then((r) => toPage<WfTodoItem>(r)),

  done: (params: { page: number; pageSize: number; definitionId?: WfId; businessKey?: string }) =>
    client
      .GET('/api/v1/workflow/task/done', {
        params: {
          query: {
            ...pageParams(params),
            DefinitionId: params.definitionId,
            BusinessKey: params.businessKey,
          },
        },
      })
      .then((r) => toPage<WfDoneItem>(r)),

  approve: (body: WfTaskActionInput) =>
    client
      .POST('/api/v1/workflow/task/approve', { body })
      .then((r) => unwrap<WfEngineResult>(r)),

  reject: (body: WfTaskActionInput) =>
    client
      .POST('/api/v1/workflow/task/reject', { body })
      .then((r) => unwrap<WfEngineResult>(r)),

  transfer: (body: WfTaskActionInput) =>
    client
      .POST('/api/v1/workflow/task/transfer', { body })
      .then((r) => unwrap<WfEngineResult>(r)),

  return: (body: WfTaskActionInput) =>
    client
      .POST('/api/v1/workflow/task/return', { body })
      .then((r) => unwrap<WfEngineResult>(r)),

  delegate: (body: WfTaskActionInput) =>
    client
      .POST('/api/v1/workflow/task/delegate', { body })
      .then((r) => unwrap<WfEngineResult>(r)),

  addSign: (body: WfTaskActionInput) =>
    client
      .POST('/api/v1/workflow/task/add-sign', { body })
      .then((r) => unwrap<WfEngineResult>(r)),

  removeSign: (body: WfTaskActionInput) =>
    client
      .POST('/api/v1/workflow/task/remove-sign', { body })
      .then((r) => unwrap<WfEngineResult>(r)),

  takeBack: (body: WfTaskActionInput) =>
    client
      .POST('/api/v1/workflow/task/take-back', { body })
      .then((r) => unwrap<WfEngineResult>(r)),

  urge: (body: WfTaskActionInput) =>
    client
      .POST('/api/v1/workflow/task/urge', { body })
      .then((r) => unwrap<boolean>(r)),
}

export const wfDelegationApi = {
  page: (params: { page: number; pageSize: number; originalUserId?: WfId; enabled?: boolean }) =>
    client
      .GET('/api/v1/workflow/delegation/page', {
        params: {
          query: {
            ...pageParams(params),
            OriginalUserId: params.originalUserId,
            Enabled: params.enabled,
          },
        },
      })
      .then((r) => toPage<WfDelegationRule>(r)),

  add: (body: WfDelegationRuleInput) =>
    client.POST('/api/v1/workflow/delegation/add', { body }).then((r) => unwrap<WfDelegationRule>(r)),

  update: (id: WfId, body: WfDelegationRuleInput) =>
    client
      .PUT('/api/v1/workflow/delegation/{id}', { params: { path: { id: workflowPathId(id) } }, body })
      .then((r) => unwrap<WfDelegationRule>(r)),

  remove: (id: WfId, requestId: string) =>
    client
      .DELETE('/api/v1/workflow/delegation/{id}', {
        params: { path: { id: workflowPathId(id) }, query: { requestId } },
      })
      .then((r) => unwrap<boolean>(r)),
}

export const wfParticipantApi = {
  /** 审批选人:启用用户的 id / 姓名 / 账号。登录即可,不要求用户管理权限。 */
  page: (params: { page: number; pageSize: number; keyword?: string }) =>
    client
      .GET('/api/v1/workflow/participant/page', {
        params: {
          query: {
            ...pageParams(params),
            Keyword: params.keyword,
          },
        },
      })
      .then((r) => toPage<WfParticipantCandidate>(r)),
}

export const wfCcApi = {
  page: (params: { page: number; pageSize: number; definitionId?: WfId; onlyUnread?: boolean; businessKey?: string }) =>
    client
      .GET('/api/v1/workflow/cc/page', {
        params: {
          query: {
            ...pageParams(params),
            DefinitionId: params.definitionId,
            OnlyUnread: params.onlyUnread,
            BusinessKey: params.businessKey,
          },
        },
      })
      .then((r) => toPage<WfCcItem>(r)),

  read: (id: WfId) =>
    client
      .POST('/api/v1/workflow/cc/read', { body: { id: workflowPathId(id) } })
      .then((r) => unwrap<boolean>(r)),
}

export const wfOutboxApi = {
  page: (params: { page: number; pageSize: number; status?: WfOutboxStatus; messageType?: string }) =>
    client
      .GET('/api/v1/workflow/outbox/page', {
        params: {
          query: {
            ...pageParams(params),
            Status: params.status,
            MessageType: params.messageType,
          },
        },
      })
      .then((r) => toPage<WfOutboxItem>(r)),

  replay: (id: WfId, requestId?: string) =>
    client
      .POST('/api/v1/workflow/outbox/{id}/replay', {
        params: { path: { id: workflowPathId(id) }, query: { requestId } },
      })
      .then((r) => unwrap<WfOutboxItem>(r)),
}

export const wfMobileShareApi = {
  getPreference: () =>
    client
      .GET('/api/v1/workflow/mobile-share/preference', {})
      .then((r) => unwrap<WfMobileUserPref>(r)),

  setPreference: (enabled: boolean) =>
    client
      .PUT('/api/v1/workflow/mobile-share/preference', { body: { enabled } })
      .then((r) => unwrap<WfMobileUserPref>(r)),

  send: (body: WfMobileShareSendInput) =>
    client
      .POST('/api/v1/workflow/mobile-share/send', { body })
      .then((r) => unwrap<WfMobileShareSendResult>(r)),

  page: (params: { page: number; pageSize: number; instanceId?: WfId; status?: WfMobileShareStatus }) =>
    client
      .GET('/api/v1/workflow/mobile-share/page', {
        params: {
          query: {
            ...pageParams(params),
            InstanceId: params.instanceId,
            Status: params.status,
          },
        },
      })
      .then((r) => toPage<WfMobileShareItem>(r)),

  revoke: (id: WfId) =>
    client
      .POST('/api/v1/workflow/mobile-share/revoke', { body: { id: workflowPathId(id) } })
      .then((r) => unwrap<boolean>(r)),
}

const MOBILE_API_BASE = (import.meta.env.VITE_API_BASE ?? '').replace(/\/+$/, '')

interface MobileEnvelopeBody<T> {
  code?: number
  msgKey?: string
  args?: Record<string, unknown>
  message?: string
  data?: T
}

async function mobileFetch<T>(
  path: string,
  options: {
    method: 'GET' | 'POST'
    token: string
    unlockTicket?: string | null
    body?: unknown
  },
): Promise<T> {
  const headers: Record<string, string> = {
    'X-Wf-Share-Token': options.token,
  }
  if (options.unlockTicket) headers['X-Wf-Share-Unlock'] = options.unlockTicket
  if (options.body !== undefined) headers['Content-Type'] = 'application/json'

  const response = await fetch(`${MOBILE_API_BASE}${path}`, {
    method: options.method,
    headers,
    credentials: 'omit',
    referrerPolicy: 'no-referrer',
    body: options.body === undefined ? undefined : JSON.stringify(options.body),
  })

  let payload: MobileEnvelopeBody<T> | null = null
  try {
    payload = (await response.json()) as MobileEnvelopeBody<T>
  } catch {
    throw new ApiError(response.status, undefined, undefined, response.statusText || 'Malformed API response')
  }

  if (!payload || typeof payload.code !== 'number') {
    throw new ApiError(response.status, undefined, undefined, 'Malformed API response')
  }
  if (!response.ok || payload.code !== 0) {
    throw new ApiError(payload.code, payload.msgKey, payload.args, payload.message)
  }
  return payload.data as T
}

/** 匿名移动端审批 API：独立 fetch（credentials: 'omit'），绝不触碰后台登录态与刷新拦截器。 */
export const wfMobilePublicApi = {
  envelope: (token: string, unlockTicket?: string | null) =>
    mobileFetch<WfMobileEnvelope>('/api/v1/workflow/mobile/envelope', {
      method: 'GET',
      token,
      unlockTicket,
    }),

  unlock: (token: string, accessCode: string) =>
    mobileFetch<WfMobileUnlockResult>('/api/v1/workflow/mobile/unlock', {
      method: 'POST',
      token,
      body: { accessCode },
    }),

  decide: (token: string, unlockTicket: string, body: WfMobileDecideInput) =>
    mobileFetch<WfMobileEnvelope>('/api/v1/workflow/mobile/decide', {
      method: 'POST',
      token,
      unlockTicket,
      body,
    }),
}
