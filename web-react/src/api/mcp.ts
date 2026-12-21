import { client } from './client'
import { unwrap } from './index'
import type { ApiId } from '@/types/api'
import type { McpDashboard, McpGrant, McpGrantInput, McpIssuedGrant } from '@/types/mcp'

export const mcpPermissions = {
  list: 'GET:/api/v1/sys/mcp/{userid}',
  revoke: 'DELETE:/api/v1/sys/mcp/{userid}/{id}',
  revokeAll: 'DELETE:/api/v1/sys/mcp/{userid}',
}

export const mcpApi = {
  dashboard: () => client.GET('/api/v1/personal/mcp', {}).then(unwrap<McpDashboard>),
  issue: (body: McpGrantInput) => client.POST('/api/v1/personal/mcp', { body }).then(unwrap<McpIssuedGrant>),
  revoke: (id: ApiId) => client.DELETE('/api/v1/personal/mcp/{id}', { params: { path: { id } } }).then(unwrap<boolean>),

  userGrants: (userId: ApiId) =>
    client.GET('/api/v1/sys/mcp/{userId}', { params: { path: { userId } } }).then(unwrap<McpGrant[]>),
  revokeUserGrant: (userId: ApiId, id: ApiId) =>
    client.DELETE('/api/v1/sys/mcp/{userId}/{id}', { params: { path: { userId, id } } }).then(unwrap<boolean>),
  revokeAllUserGrants: (userId: ApiId) =>
    client.DELETE('/api/v1/sys/mcp/{userId}', { params: { path: { userId } } }).then(unwrap<boolean>),
}
