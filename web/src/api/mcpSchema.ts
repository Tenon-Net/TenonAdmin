import type { ApiId } from '@/types/api'
import type { McpGrant, McpIssueInput, McpIssuedGrant, McpOverview } from '@/types/mcp'

type Operation<T, Params = { path?: never }, Body = never> = {
  parameters: Params
  responses: { 200: { content: { 'application/json': { code: number; data?: T } } } }
} & ([Body] extends [never] ? { requestBody?: never } : { requestBody: { content: { 'application/json': Body } } })

type UserPath = { path: { userId: ApiId } }

/** 未启用 MCP 的宿主不会生成这些路径，装配本包的宿主优先使用生成契约。 */
export interface McpPaths {
  '/api/v1/personal/mcp': {
    get: Operation<McpOverview>
    post: Operation<McpIssuedGrant, { path?: never }, McpIssueInput>
  }
  '/api/v1/personal/mcp/{id}': { delete: Operation<boolean, { path: { id: ApiId } }> }
  '/api/v1/sys/mcp/{userId}': {
    get: Operation<McpGrant[], UserPath>
    delete: Operation<boolean, UserPath>
  }
  '/api/v1/sys/mcp/{userId}/{id}': { delete: Operation<boolean, { path: { userId: ApiId; id: ApiId } }> }
}
