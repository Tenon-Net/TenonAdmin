import type { ApiId as Id } from '@/types/api'

/** 可选接入包的静态 DTO。宿主未装此包时，生成的 OpenAPI 不包含这些类型。 */
export interface IntegrationSchemas {
  IntegrationAppListItem: {
    id?: number | string
    code?: string
    name?: string
    description?: null | string
    enabled?: boolean
    ownerOrgId?: null | number | string
    ownerOrgName?: null | string
    rateLimitPerMinute?: null | number | string
    activeCredentialCount?: number | string
    lastUsedAt?: null | string
    createTime?: string
  }
  IntegrationAppDetail: IntegrationSchemas['IntegrationAppListItem'] & {
    updateTime?: null | string
    credentials?: IntegrationSchemas['OpenAppCredentialView'][]
  }
  IntegrationAppCreateInput: {
    code?: string
    name?: string
    description?: null | string
    ownerOrgId?: null | number | string
    rateLimitPerMinute?: null | number | string
    enabled?: boolean
  }
  IntegrationAppUpdateInput: {
    name?: string
    description?: null | string
    ownerOrgId?: null | number | string
    rateLimitPerMinute?: null | number | string
  }
  OpenAppCredentialView: {
    id?: number | string
    appId?: number | string
    keyId?: string
    name?: null | string
    status?: IntegrationSchemas['OpenAppCredentialStatus']
    expiresAt?: null | string
    revokedAt?: null | string
    revokedBy?: null | number | string
    revokedByName?: null | string
    rotatedFromId?: null | number | string
    lastUsedAt?: null | string
    createTime?: string
  }
  OpenAppCredentialIssued: {
    credential?: IntegrationSchemas['OpenAppCredentialView']
    apiKey?: string
  }
  OpenAppCredentialCreateInput: {
    name?: null | string
    expiresAt?: null | string
    neverExpires?: boolean
  }
  OpenAppCredentialRotateInput: {
    overlapHours?: null | number | string
    name?: null | string
    expiresAt?: null | string
    neverExpires?: boolean
  }
  OpenAppCredentialExpiryInput: {
    expiresAt?: null | string
    neverExpires?: boolean
  }
  OpenAppGrantView: {
    permissions?: string[]
    stale?: string[]
  }
  OpenAppScopeBindingView: {
    scopeKey?: string
    scopeName?: null | string
    allValues?: boolean
    values?: string[]
  }
  OpenAppScopeBindingInput: {
    scopeKey?: string
    allValues?: boolean
    values?: string[]
  }
  OpenApiEndpointInfo: {
    permission: string
    httpMethod: string
    route: string
    version: string
    scopeKey: string
    summary: null | string
    group: string
  }
  OpenApiScopePolicyInfo: {
    key: string
    name: string
  }
  OpenApiScopeOption: {
    value: string
    label: string
    parentValue?: null | string
  }
  IntegrationCatalogMeta: {
    openApiVersions?: string[]
    defaultCredentialLifetimeDays?: number | string
    maxCredentialLifetimeDays?: number | string
    defaultRotationOverlapHours?: number | string
    maxRotationOverlapHours?: number | string
    defaultRateLimitPerMinute?: number | string
  }
  InboundLogView: {
    id?: number | string
    appId?: null | number | string
    appCode?: null | string
    credentialId?: null | number | string
    keyId?: null | string
    httpMethod?: string
    route?: string
    path?: string
    statusCode?: number | string
    resultCode?: number | string
    outcome?: IntegrationSchemas['InboundCallOutcome']
    failureReason?: null | string
    elapsedMs?: number | string
    traceId?: string
    clientRequestId?: null | string
    clientIp?: null | string
    createTime?: string
  }
  OutboundLogView: {
    id?: number | string
    target?: string
    operation?: null | string
    httpMethod?: string
    url?: string
    statusCode?: null | number | string
    outcome?: IntegrationSchemas['OutboundOutcome']
    reason?: null | string
    errorSummary?: null | string
    elapsedMs?: number | string
    callId?: string
    traceId?: null | string
    deliveryId?: null | number | string
    attemptNo?: null | number | string
    createTime?: string
  }
  OutboundTargetView: {
    name?: string
    baseUrl?: string
    timeoutSeconds?: number | string
    authType?: IntegrationSchemas['OutboundAuthType']
    authHeaderName?: null | string
    trustedCidrs?: string[]
    hasCredential?: boolean
  }
  DeliveryListItem: {
    id?: number | string
    deliveryKey?: string
    adapter?: string
    operation?: string
    businessKey?: null | string
    status?: IntegrationSchemas['DeliveryStatus']
    attemptCount?: number | string
    maxAttempts?: number | string
    attemptsInBudget?: number | string
    nextAttemptAt?: null | string
    lastOutcome?: null | IntegrationSchemas['OutboundOutcome']
    lastError?: null | string
    remoteReference?: null | string
    createTime?: string
    completedAt?: null | string
  }
  DeliveryDetail: IntegrationSchemas['DeliveryListItem'] & {
    payloadJson?: string
    fence?: number | string
    deadlineAt?: null | string
    confirmDeadlineAt?: null | string
    verifyBeforeSend?: boolean
    leaseUntil?: null | string
    leaseOwner?: null | string
    resolvedBy?: null | number | string
    resolvedByName?: null | string
    resolutionNote?: null | string
    adapterRegistered?: boolean
    supportsIdempotency?: boolean
    supportsQuery?: boolean
    allowedActions?: string[]
    attempts?: IntegrationSchemas['DeliveryAttemptView'][]
  }
  DeliveryAttemptView: {
    id?: number | string
    attemptNo?: number | string
    kind?: IntegrationSchemas['DeliveryAttemptKind']
    trigger?: IntegrationSchemas['DeliveryAttemptTrigger']
    operatorId?: null | number | string
    operatorName?: null | string
    startedAt?: null | string
    finishedAt?: null | string
    outcome?: string
    httpStatus?: null | number | string
    callId?: null | string
    errorSummary?: null | string
    note?: null | string
    nodeName?: null | string
  }
  DeliveryStatusCount: {
    status: IntegrationSchemas['DeliveryStatus']
    count: number | string
  }
  DeliveryActionInput: {
    note?: null | string
    fence?: null | number | string
  }
  OpenAppCredentialStatus: number
  InboundCallOutcome: number
  OutboundOutcome: number
  OutboundAuthType: number
  DeliveryStatus: number
  DeliveryAttemptKind: number
  DeliveryAttemptTrigger: number
}

type ById = { path: { id: Id } }
type ByCredential = { path: { id: Id; credentialId: Id } }
type PageQuery = { Current?: number | string; Size?: number | string; SortField?: string; SortOrder?: string }
type TimeQuery = PageQuery & { StartTime?: string; EndTime?: string }
type Envelope<T> = {
  code?: number | string
  msgKey?: string | null
  args?: Record<string, unknown> | null
  message?: string | null
  data?: T | null
}
type Page<T> = { items?: T[]; total?: number | string }
type Operation<T, Params = { path?: never }, Body = never> = {
  parameters: Params
  responses: { 200: { content: { 'application/json': Envelope<T> } } }
} & ([Body] extends [never] ? { requestBody?: never } : { requestBody: { content: { 'application/json': Body } } })

type S = IntegrationSchemas
type DeliveryActionPath = { post: Operation<S['DeliveryDetail'], ById, S['DeliveryActionInput']> }

/** 仅为宿主未暴露的路径提供类型，真实宿主存在同名路径时优先使用生成契约。 */
export interface IntegrationPaths {
  '/api/v1/integration/app/page': {
    get: Operation<Page<S['IntegrationAppListItem']>, { query?: PageQuery & { Keyword?: string; Enabled?: boolean } }>
  }
  '/api/v1/integration/app': { post: Operation<Id, { path?: never }, S['IntegrationAppCreateInput']> }
  '/api/v1/integration/app/{id}': {
    get: Operation<S['IntegrationAppDetail'], ById>
    put: Operation<boolean, ById, S['IntegrationAppUpdateInput']>
    delete: Operation<boolean, ById>
  }
  '/api/v1/integration/app/{id}/enable': { post: Operation<boolean, ById> }
  '/api/v1/integration/app/{id}/disable': { post: Operation<boolean, ById> }
  '/api/v1/integration/app/{id}/credentials': {
    get: Operation<S['OpenAppCredentialView'][], ById>
    post: Operation<S['OpenAppCredentialIssued'], ById, S['OpenAppCredentialCreateInput']>
  }
  '/api/v1/integration/app/{id}/credentials/{credentialId}/rotate': {
    post: Operation<S['OpenAppCredentialIssued'], ByCredential, S['OpenAppCredentialRotateInput']>
  }
  '/api/v1/integration/app/{id}/credentials/{credentialId}/revoke': { post: Operation<boolean, ByCredential> }
  '/api/v1/integration/app/{id}/credentials/{credentialId}': { delete: Operation<boolean, ByCredential> }
  '/api/v1/integration/app/{id}/credentials/{credentialId}/expiry': {
    put: Operation<boolean, ByCredential, S['OpenAppCredentialExpiryInput']>
  }
  '/api/v1/integration/app/{id}/grants': {
    get: Operation<S['OpenAppGrantView'], ById>
    put: Operation<boolean, ById, { permissions: string[] }>
  }
  '/api/v1/integration/app/{id}/scopes': {
    get: Operation<S['OpenAppScopeBindingView'][], ById>
    put: Operation<boolean, ById, { bindings: S['OpenAppScopeBindingInput'][] }>
  }
  '/api/v1/integration/catalog/meta': { get: Operation<S['IntegrationCatalogMeta']> }
  '/api/v1/integration/catalog/endpoints': { get: Operation<S['OpenApiEndpointInfo'][]> }
  '/api/v1/integration/catalog/scopes': { get: Operation<S['OpenApiScopePolicyInfo'][]> }
  '/api/v1/integration/catalog/scopes/{key}/options': {
    get: Operation<S['OpenApiScopeOption'][], { path: { key: string }; query?: { keyword?: string } }>
  }
  '/api/v1/integration/catalog/open-api/{version}': {
    get: {
      parameters: { path: { version: string } }
      responses: { 200: { content: { 'application/json': string } } }
    }
  }
  '/api/v1/integration/inbound-log/page': {
    get: Operation<Page<S['InboundLogView']>, { query?: TimeQuery & {
      AppId?: Id; Route?: string; Outcome?: number; TraceId?: string; ClientRequestId?: string; KeyId?: string; ResultCode?: number
    } }>
  }
  '/api/v1/integration/outbound-log/page': {
    get: Operation<Page<S['OutboundLogView']>, { query?: TimeQuery & {
      Target?: string; Operation?: string; Outcome?: number; DeliveryId?: Id; CallId?: string; TraceId?: string
    } }>
  }
  '/api/v1/integration/outbound-log/targets': { get: Operation<S['OutboundTargetView'][]> }
  '/api/v1/integration/delivery/page': {
    get: Operation<Page<S['DeliveryListItem']>, { query?: TimeQuery & {
      Id?: Id; Status?: number; Statuses?: number[]; Adapter?: string; Operation?: string; DeliveryKey?: string; BusinessKey?: string
    } }>
  }
  '/api/v1/integration/delivery/summary': { get: Operation<S['DeliveryStatusCount'][]> }
  '/api/v1/integration/delivery/{id}': { get: Operation<S['DeliveryDetail'], ById> }
  '/api/v1/integration/delivery/{id}/retry': DeliveryActionPath
  '/api/v1/integration/delivery/{id}/query': DeliveryActionPath
  '/api/v1/integration/delivery/{id}/confirm-succeeded': DeliveryActionPath
  '/api/v1/integration/delivery/{id}/confirm-not-executed': DeliveryActionPath
  '/api/v1/integration/delivery/{id}/cancel': DeliveryActionPath
}
