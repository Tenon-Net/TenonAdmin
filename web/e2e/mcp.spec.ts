import { expect, test } from '@playwright/test'
import { enterSystemApp, login } from './helpers'

// 签发令牌只留在测试变量与隔离宿主，避免浏览器工件记录凭据。
test.use({ trace: 'off', screenshot: 'off', video: 'off' })

test('个人中心签发只读 MCP 令牌，撤销后立即失效', async ({ page }) => {
  const client = 'Playwright MCP'
  const toolName = 'get_current_user'
  const apiBase = process.env.TENON_E2E_API_BASE
  if (!apiBase) throw new Error('缺少隔离的端到端测试后端地址')
  const endpoint = new URL('/mcp', apiBase)
  if (endpoint.protocol !== 'http:' || endpoint.hostname !== '127.0.0.1') {
    throw new Error('MCP 测试凭据仅用于本机隔离宿主')
  }

  await login(page)
  await enterSystemApp(page)
  await page.goto('/personal/profile')
  const entry = page.getByRole('button', { name: /MCP 客户端授权|MCP client authorizations/i })
  await entry.click()
  await expect(page.getByRole('textbox', { name: /MCP 服务地址|MCP server URL/i })).toHaveValue(endpoint.href)

  await page.getByRole('textbox', { name: /客户端名称|Client name/i }).fill(client)
  const issue = page.getByRole('button', { name: /生成个人令牌|Generate personal token/i })
  await expect(issue).toBeDisabled()
  await page.getByRole('checkbox', { name: new RegExp(toolName) }).check()
  await issue.click()

  const tokenInput = page.getByRole('textbox', { name: /个人 MCP 令牌|Personal MCP token/i })
  await expect(tokenInput).toBeVisible()
  const token = await tokenInput.inputValue()
  expect(token.length).toBeGreaterThan(32)
  await page.getByRole('button', { name: /关闭令牌显示|Close token display/i }).click()
  await expect(tokenInput).toHaveCount(0)

  // 使用显示过的测试令牌直接连接同一个后端，不读浏览器 JWT。
  const rpc = (id: number, method: string, params?: object) => fetch(endpoint, {
    method: 'POST',
    headers: {
      Accept: 'application/json, text/event-stream',
      'Content-Type': 'application/json',
      Authorization: `Bearer ${token}`,
      'MCP-Protocol-Version': '2025-11-25',
    },
    body: JSON.stringify({ jsonrpc: '2.0', id, method, params }),
    redirect: 'error',
    signal: AbortSignal.timeout(5_000),
  })

  const listed = await rpc(1, 'tools/list')
  expect(listed.status).toBe(200)
  const listing = await listed.json() as { result: { tools: { name: string }[] } }
  expect(listing.result.tools.map((tool) => tool.name)).toEqual([toolName])

  const called = await rpc(2, 'tools/call', { name: toolName, arguments: {} })
  expect(called.status).toBe(200)
  const call = await called.json() as {
    result: { isError: boolean; structuredContent: { isSuperAdmin: boolean } }
  }
  expect(call.result.isError).toBe(false)
  expect(call.result.structuredContent.isSuperAdmin).toBe(true)

  const denied = await rpc(3, 'tools/call', { name: 'query_exception_logs', arguments: {} })
  expect(denied.status).toBe(200)
  const rejection = await denied.json() as { error: { code: number } }
  expect(rejection.error.code).toBe(-32602)

  const revoke = page.getByRole('button', {
    name: /撤销 Playwright MCP 的授权|Revoke authorization for Playwright MCP/i,
  })
  await revoke.click()
  await page.getByRole('button', { name: /^(确定|Confirm)$/i }).click()
  await expect(page.getByText(/^(已失效|Inactive)$/i)).toBeVisible()
  await expect(revoke).toHaveCount(0)
  await expect(entry).toBeVisible()
  expect((await rpc(4, 'tools/list')).status).toBe(401)
})
