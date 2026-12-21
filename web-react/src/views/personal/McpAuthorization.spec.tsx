import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { App as AntdApp } from 'antd'
import '@/locales'
import zhCN from '@/locales/zh-CN'
import { mcpApi, mcpPermissions } from '@/api/mcp'
import { useAuthStore } from '@/stores/auth'
import type { McpDashboard, McpGrant } from '@/types/mcp'
import McpAuthorization from './McpAuthorization'

const grant: McpGrant = {
  id: '90071992547409933',
  clientName: 'Qoder CN',
  tools: ['inspect_user_permissions'],
  active: true,
  sessionBound: true,
  createdAt: '2026-12-21T09:00:00Z',
  expiresAt: '2026-12-21T17:00:00Z',
  lastUsedAt: null,
  kind: 'personal',
}
const dashboard: McpDashboard = {
  tools: [{ name: 'inspect_user_permissions', description: '查看授权来源', requiresSession: true }],
  grants: [],
  requireSession: false,
  tokenHours: 168,
  boundHours: 8,
  resourceUrl: 'https://admin.test/mcp',
  oAuthEnabled: true,
}

const mount = () => render(<AntdApp><McpAuthorization /></AntdApp>)
const userId = '90071992547409999'
const issuedToken = 'test-token-for-copy'

beforeEach(() => {
  useAuthStore.setState({ permissionsLoaded: true, permissionCodes: [], isSuperAdmin: false })
  vi.spyOn(mcpApi, 'dashboard').mockResolvedValue(dashboard)
})

afterEach(() => {
  cleanup()
  vi.restoreAllMocks()
})

describe('MCP 授权管理', () => {
  it.each([true, false])('按概览中的 oAuthEnabled=%s 显示或隐藏浏览器授权提示', async (oAuthEnabled) => {
    vi.mocked(mcpApi.dashboard).mockResolvedValue({ ...dashboard, oAuthEnabled })
    mount()
    await screen.findByText(dashboard.resourceUrl)
    expect(screen.queryByText(zhCN.mcp.oauthHint) !== null).toBe(oAuthEnabled)
  })

  it('选择工具后提示会话约束，签发后可复制，关闭后清除令牌原文', async () => {
    const issue = vi.spyOn(mcpApi, 'issue').mockResolvedValue({ grant, token: issuedToken })
    const copy = vi.fn().mockResolvedValue(undefined)
    vi.spyOn(navigator.clipboard, 'writeText').mockImplementation(copy)
    mount()
    await screen.findByText('授权有效期为 168 小时，退出当前网页后仍可使用。')
    fireEvent.change(screen.getByLabelText('客户端名称'), { target: { value: ' Qoder CN ' } })
    fireEvent.click(screen.getByRole('checkbox', { name: /inspect_user_permissions/ }))
    expect(await screen.findByText('授权最长 8 小时。当前网页会话退出、过期或被强退时，授权随即失效。')).toBeTruthy()
    fireEvent.click(screen.getByRole('button', { name: '签发个人令牌' }))
    const tokenTitle = await screen.findByText('个人令牌只显示一次')
    expect(issue).toHaveBeenCalledWith({ clientName: 'Qoder CN', tools: ['inspect_user_permissions'] })
    const tokenAlert = within(tokenTitle.closest('[role="alert"]') as HTMLElement)
    expect(tokenAlert.getByText(issuedToken)).toBeTruthy()
    fireEvent.click(tokenAlert.getByRole('button', { name: /复\s*制/ }))
    await waitFor(() => expect(copy).toHaveBeenCalledWith(issuedToken))
    fireEvent.click(tokenAlert.getByRole('button', { name: '关闭令牌显示' }))
    expect(screen.queryByText(issuedToken)).toBeNull()
    expect(screen.getByText('Qoder CN')).toBeTruthy()
    expect(screen.queryByText('管理用户的 MCP 授权')).toBeNull()
    for (const storage of [localStorage, sessionStorage]) {
      const entries = Array.from({ length: storage.length }, (_, i) => storage.getItem(storage.key(i)!))
      expect(JSON.stringify(entries)).not.toContain(issuedToken)
    }
  })

  it.each([true, false])('撤销本人授权时保留大整数 ID，当前可用状态为 %s', async (active) => {
    vi.mocked(mcpApi.dashboard).mockResolvedValue({ ...dashboard, grants: [{ ...grant, active, revocable: true }] })
    const revoke = vi.spyOn(mcpApi, 'revoke').mockResolvedValue(true)
    mount()
    if (!active) await screen.findByText('当前不可用')
    fireEvent.click(await screen.findByRole('button', { name: '撤销授权' }))
    await screen.findByText('撤销 Qoder CN 的授权？该授权将在客户端下次调用时失效。')
    fireEvent.click(screen.getByRole('button', { name: /确\s*定/ }))
    await screen.findByText('已失效')
    expect(revoke).toHaveBeenCalledWith(grant.id)
    expect(screen.getByRole('button', { name: '撤销授权' }).hasAttribute('disabled')).toBe(true)
  })

  it('撤销刚签发的授权时移除仍在展示的令牌', async () => {
    vi.spyOn(mcpApi, 'issue').mockResolvedValue({ grant, token: issuedToken })
    vi.spyOn(mcpApi, 'revoke').mockResolvedValue(true)
    mount()
    fireEvent.change(await screen.findByLabelText('客户端名称'), { target: { value: grant.clientName } })
    fireEvent.click(screen.getByRole('checkbox', { name: /inspect_user_permissions/ }))
    fireEvent.click(screen.getByRole('button', { name: '签发个人令牌' }))
    await screen.findByText(issuedToken)
    fireEvent.click(screen.getByRole('button', { name: '撤销授权' }))
    fireEvent.click(await screen.findByRole('button', { name: /确\s*定/ }))
    await screen.findByText('已失效')
    expect(screen.queryByText(issuedToken)).toBeNull()
  })

  it('仅有全部撤销权限时，不读取用户授权列表', async () => {
    const load = vi.spyOn(mcpApi, 'userGrants').mockResolvedValue([])
    const revokeAll = vi.spyOn(mcpApi, 'revokeAllUserGrants').mockResolvedValue(true)
    useAuthStore.setState({ permissionCodes: [mcpPermissions.revokeAll] })
    mount()
    fireEvent.change(await screen.findByLabelText('用户 ID'), { target: { value: userId } })
    fireEvent.click(screen.getByRole('button', { name: '撤销全部 MCP 授权' }))
    fireEvent.click(await screen.findByRole('button', { name: /确\s*定/ }))
    await waitFor(() => expect(revokeAll).toHaveBeenCalledWith(userId))
    expect(load).not.toHaveBeenCalled()
  })

  it('管理操作分别检查权限，全部撤销发送原始用户 ID', async () => {
    const load = vi.spyOn(mcpApi, 'userGrants').mockResolvedValue([{ ...grant, active: false, revocable: true }])
    const revokeAll = vi.spyOn(mcpApi, 'revokeAllUserGrants').mockResolvedValue(true)
    useAuthStore.setState({ permissionCodes: [mcpPermissions.list, mcpPermissions.revokeAll] })
    mount()
    fireEvent.change(await screen.findByLabelText('用户 ID'), { target: { value: userId } })
    fireEvent.click(screen.getByRole('button', { name: /查\s*询|搜\s*索/ }))
    await screen.findByText(`用户 ${userId} 的授权`)
    expect(load).toHaveBeenCalledWith(userId)
    expect(screen.queryByRole('button', { name: '撤销授权' })).toBeNull()
    fireEvent.click(screen.getByRole('button', { name: '撤销全部 MCP 授权' }))
    await screen.findByText(`撤销用户 ${userId} 的全部 MCP 授权？该用户的所有已授权客户端都需要重新授权。`)
    fireEvent.click(screen.getByRole('button', { name: /确\s*定/ }))
    await waitFor(() => expect(revokeAll).toHaveBeenCalledWith(userId))
    await waitFor(() => expect(load).toHaveBeenCalledTimes(2))
  })
})
