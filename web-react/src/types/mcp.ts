import type { components } from '@/api/schema'
import type { ApiId } from '@/types/api'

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

interface McpDashboardFallback {
  tools: { name: string; description: string; requiresSession: boolean }[]
  grants: McpGrant[]
  requireSession: boolean
  tokenHours: number
  boundHours: number
  resourceUrl: string
  oAuthEnabled: boolean
}

/** 优先使用宿主生成的概览契约，仅在未装配 MCP 时使用备用类型。 */
export type McpDashboard = components['schemas'] extends { McpOverview: infer T } ? T : McpDashboardFallback

export interface McpGrantInput {
  clientName: string
  tools: string[]
}

export interface McpIssuedGrant {
  token: string
  grant: McpGrant
}
