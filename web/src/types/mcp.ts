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

export interface McpOverview {
  tools: McpTool[]
  grants: McpGrant[]
  requireSession: boolean
  tokenHours: number
  boundHours: number
  resourceUrl: string
  oauthEnabled: boolean
}

export interface McpIssueInput {
  clientName: string
  tools: string[]
}

export interface McpIssuedGrant {
  token: string
  grant: McpGrant
}
