import type { ApiId } from '@/types/api'
import type { McpDashboard, McpGrant, McpGrantInput, McpIssuedGrant } from '@/types/mcp'

type Operation<T, Params = { path?: never }, Body = never> = {
  parameters: Params
  responses: { 200: { content: { 'application/json': { code: number; data?: T } } } }
} & ([Body] extends [never] ? { requestBody?: never } : { requestBody: { content: { 'application/json': Body } } })

type UserPath = { path: { userId: ApiId } }

/** 仅补充未启用 MCP 的宿主生成 OpenAPI 时缺少的路径。 */
export interface McpPaths {
  '/api/v1/personal/mcp': {
    get: Operation<McpDashboard>
    post: Operation<McpIssuedGrant, { path?: never }, McpGrantInput>
  }
  '/api/v1/personal/mcp/{id}': { delete: Operation<boolean, { path: { id: ApiId } }> }
  '/api/v1/sys/mcp/{userId}': {
    get: Operation<McpGrant[], UserPath>
    delete: Operation<boolean, UserPath>
  }
  '/api/v1/sys/mcp/{userId}/{id}': { delete: Operation<boolean, { path: { userId: ApiId; id: ApiId } }> }
}
