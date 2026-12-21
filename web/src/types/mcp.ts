import type { components } from '@/api/schema'
import type { ApiId } from './api'

export interface McpGrant {
  id: ApiId
  clientName: string
  tools: string[]
  sessionBound: boolean
  expiresAt: string
  lastUsedAt: string | null
  createdAt: string
  kind: string
  active: boolean
  revocable?: boolean
}

export interface McpTool {
  name: string
  description: string
  requiresSession: boolean
}

interface McpOverviewFallback {
  tools: McpTool[]
  grants: McpGrant[]
  requireSession: boolean
  tokenHours: number
  boundHours: number
  resourceUrl: string
  oAuthEnabled: boolean
}

/** 优先使用宿主生成的概览契约，仅在未装配 MCP 时使用备用类型。 */
export type McpOverview = components['schemas'] extends { McpOverview: infer T } ? T : McpOverviewFallback

export interface McpIssueInput {
  clientName: string
  tools: string[]
}

export interface McpIssuedGrant {
  token: string
  grant: McpGrant
}
