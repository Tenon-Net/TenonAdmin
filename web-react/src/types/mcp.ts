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

export interface McpDashboard {
  tools: { name: string; description: string; requiresSession: boolean }[]
  grants: McpGrant[]
  requireSession: boolean
  tokenHours: number
  boundHours: number
  resourceUrl: string
  oauthEnabled: boolean
}

export interface McpGrantInput {
  clientName: string
  tools: string[]
}

export interface McpIssuedGrant {
  token: string
  grant: McpGrant
}
