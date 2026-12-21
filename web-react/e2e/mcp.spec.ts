import { expect, test } from '@playwright/test'
import { confirmModal } from './antd'
import { enterSystemApp, login } from './helpers'

// 这条用例会读取短时测试令牌。关闭 Playwright 附件，令牌只留在本次执行的内存里。
test.use({ trace: 'off', screenshot: 'off', video: 'off' })

const protocolVersion = '2025-11-25'
const readOnlyTool = 'get_current_user'

interface RpcResponse {
  result?: {
    protocolVersion?: string
    tools?: { name: string; annotations?: { readOnlyHint?: boolean } }[]
    content?: { text: string }[]
  }
  error?: { code: number }
}

test('个人中心签发只读 MCP 授权，调用仅限已选工具，撤销后立即失效', async ({ page }) => {
  test.setTimeout(60_000)
  const apiBase = process.env.TENON_E2E_API_BASE
  if (!apiBase) throw new Error('Playwright 配置未设置测试 API 地址')
  const mcpUrl = new URL('/mcp', apiBase)
  if (mcpUrl.protocol !== 'http:' || mcpUrl.hostname !== '127.0.0.1') {
    throw new Error('MCP 测试凭据仅用于本机隔离宿主')
  }
  await login(page)
  await enterSystemApp(page)
  await page.goto('/personal/profile')
  await page.getByRole('button', { name: /^(MCP 授权|MCP authorizations)$/i }).click()

  const panel = page.locator('#mcp-authorization')
  const clientName = 'React MCP E2E'
  await panel.getByRole('textbox', { name: /客户端名称|Client name/i }).fill(clientName)
  await panel.getByRole('checkbox', { name: new RegExp(readOnlyTool) }).check()
  await panel.getByRole('button', { name: /签发个人令牌|Issue personal token/i }).click()

  const secretNotice = panel.getByRole('alert').filter({ hasText: /个人令牌只显示一次|This personal token is shown once/i })
  await expect(secretNotice.getByText(/个人令牌只显示一次|This personal token is shown once/i)).toBeVisible()
  const token = await secretNotice.evaluate((notice) => notice.textContent?.match(/\btmcp_\d+\.[A-Za-z0-9_-]{43}(?![A-Za-z0-9_-])/)?.[0])
  if (!token) throw new Error('一次性凭据未显示')
  await secretNotice.getByRole('button', { name: /关闭令牌显示|Close token display/i }).click()
  await expect(secretNotice).toHaveCount(0)

  function send(method: string, params: object, id?: number) {
    // Node 客户端通过 HTTP 调用。避免 Playwright 请求日志收集测试凭据。
    return fetch(mcpUrl, {
      method: 'POST',
      redirect: 'error',
      signal: AbortSignal.timeout(10_000),
      headers: {
        Authorization: `Bearer ${token}`,
        Accept: 'application/json, text/event-stream',
        'Content-Type': 'application/json',
        'MCP-Protocol-Version': protocolVersion,
      },
      body: JSON.stringify({ jsonrpc: '2.0', id, method, params }),
    })
  }

  async function rpc(method: string, params: object): Promise<RpcResponse> {
    const response = await send(method, params, 1)
    expect(response.status).toBe(200)
    return await response.json() as RpcResponse
  }

  const initialized = await rpc('initialize', {
    protocolVersion, capabilities: {}, clientInfo: { name: 'tenon-react-e2e', version: '1.0' },
  })
  expect(initialized.result?.protocolVersion).toBe(protocolVersion)
  expect((await send('notifications/initialized', {})).status).toBe(202)
  const tools = (await rpc('tools/list', {})).result?.tools
  expect(tools?.map((tool) => tool.name)).toEqual([readOnlyTool])
  expect(tools?.[0]?.annotations?.readOnlyHint).toBe(true)

  const current = await rpc('tools/call', { name: readOnlyTool, arguments: {} })
  const userIdentity = JSON.parse(current.result?.content?.[0]?.text ?? '{}') as { isSuperAdmin?: boolean }
  expect(userIdentity.isSuperAdmin).toBe(true)
  const denied = await rpc('tools/call', { name: 'inspect_user_permissions', arguments: { userId: 1 } })
  expect(denied.error?.code).toBe(-32602)

  const grantRow = panel.getByRole('row').filter({ hasText: clientName })
  await grantRow.getByRole('button', { name: /^(撤销授权|Revoke authorization)$/i }).click()
  await confirmModal(page)
  await expect(grantRow.getByText(/^(已失效|Inactive)$/i)).toBeVisible()
  expect((await send('tools/list', {}, 2)).status).toBe(401)
})
