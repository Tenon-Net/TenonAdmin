import { client } from './client'
import { unwrap } from './index'
import type { ApiId } from '@/types/api'
import type { McpGrant, McpIssueInput, McpIssuedGrant, McpOverview } from '@/types/mcp'

export const mcpApi = {
  overview: () => client.GET('/api/v1/personal/mcp', {}).then((r) => unwrap<McpOverview>(r)),
  /** 令牌只供本次交互展示。 */
  issue: (body: McpIssueInput) =>
    client.POST('/api/v1/personal/mcp', { body }).then((r) => unwrap<McpIssuedGrant>(r)),
  revoke: (id: ApiId) =>
    client.DELETE('/api/v1/personal/mcp/{id}', { params: { path: { id } } }).then((r) => unwrap<boolean>(r)),
  userGrants: (userId: ApiId) =>
    client.GET('/api/v1/sys/mcp/{userId}', { params: { path: { userId } } }).then((r) => unwrap<McpGrant[]>(r)),
  revokeUserGrant: (userId: ApiId, id: ApiId) =>
    client.DELETE('/api/v1/sys/mcp/{userId}/{id}', { params: { path: { userId, id } } }).then((r) => unwrap<boolean>(r)),
  revokeUserGrants: (userId: ApiId) =>
    client.DELETE('/api/v1/sys/mcp/{userId}', { params: { path: { userId } } }).then((r) => unwrap<boolean>(r)),
}
