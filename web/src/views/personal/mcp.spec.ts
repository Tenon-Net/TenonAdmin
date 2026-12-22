import { createPinia } from 'pinia'
import { NDialogProvider, NMessageProvider } from 'naive-ui'
import { createApp, h, nextTick, type App } from 'vue'
import { createI18n } from 'vue-i18n'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import zhCN from '@/locales/zh-CN'
import { useAuthStore } from '@/stores/auth'
import type { McpGrant, McpOverview } from '@/types/mcp'
import ProfilePage from './profile.vue'

const api = vi.hoisted(() => ({
  profile: vi.fn(),
  overview: vi.fn(),
  issue: vi.fn(),
  revoke: vi.fn(),
  userGrants: vi.fn(),
  revokeUserGrant: vi.fn(),
  revokeUserGrants: vi.fn(),
}))

vi.mock('@/api', async (importOriginal) => {
  const actual = await importOriginal<typeof import('@/api')>()
  return { ...actual, personalApi: { ...actual.personalApi, profile: api.profile } }
})
vi.mock('@/api/mcp', () => ({ mcpApi: api }))
vi.mock('@/components/DictSelect/index.vue', () => ({ default: { render: () => null } }))
vi.mock('@/components/ImageUpload/index.vue', () => ({ default: { render: () => null } }))

const grant: McpGrant = {
  id: '9223372036854775806',
  clientName: 'Qoder CN',
  kind: 'personal',
  tools: ['inspect_user_permissions'],
  active: true,
  sessionBound: true,
  expiresAt: '2026-12-21T16:00:00Z',
  lastUsedAt: null,
  createdAt: '2026-12-21T08:00:00Z',
}

const overview: McpOverview = {
  tools: [
    { name: 'get_current_user', description: '查看本人摘要', requiresSession: false },
    { name: 'inspect_user_permissions', description: '解释授权来源', requiresSession: true },
  ],
  grants: [],
  requireSession: false,
  tokenHours: 168,
  boundHours: 8,
  resourceUrl: 'https://mcp.example.test/mcp',
  oAuthEnabled: true,
}

let app: App<Element> | undefined
let host: HTMLElement

beforeEach(() => {
  for (const call of Object.values(api)) call.mockReset()
  api.overview.mockResolvedValue(overview)
})

afterEach(() => {
  app?.unmount()
  app = undefined
  document.body.replaceChildren()
})

function button(label: string, root: HTMLElement = host) {
  return [...root.querySelectorAll('button')].find((item) => item.textContent?.trim() === label)
}

async function press(label: string, root: HTMLElement = host) {
  const element = await vi.waitFor(() => {
    const found = button(label, root)
    expect(found).toBeDefined()
    return found!
  })
  element.click()
  await nextTick()
}

async function fill(label: string, value: string) {
  const input = host.querySelector<HTMLInputElement>(`input[aria-label="${label}"]`)
  expect(input).toBeTruthy()
  input!.value = value
  input!.dispatchEvent(new Event('input', { bubbles: true }))
  await nextTick()
}

async function mountProfile(mcpEnabled?: boolean, permissions: string[] = []) {
  api.profile.mockResolvedValue({ id: 10, account: 'alice', name: 'Alice', isSuperAdmin: false, mcpEnabled })
  const pinia = createPinia()
  const auth = useAuthStore(pinia)
  auth.permissionsLoaded = true
  auth.permissionCodes = permissions
  host = document.createElement('div')
  document.body.append(host)
  app = createApp({
    render: () => h(NMessageProvider, null, {
      default: () => h(NDialogProvider, null, { default: () => h(ProfilePage) }),
    }),
  })
  app.use(pinia)
  app.use(createI18n({ legacy: false, locale: 'zh-CN', messages: { 'zh-CN': zhCN } }))
  app.mount(host)
  await vi.waitFor(() => expect(host.querySelector<HTMLInputElement>('input[value="alice"]')).toBeTruthy())
  return auth
}

describe('个人中心 MCP 授权', () => {
  it('旧宿主没有开关时只加载个人资料', async () => {
    await mountProfile()

    expect(button('MCP 客户端授权')).toBeUndefined()
    expect(api.overview).not.toHaveBeenCalled()
  })

  it.each([true, false])('按概览中的 oAuthEnabled=%s 显示或隐藏浏览器授权提示', async (oAuthEnabled) => {
    api.overview.mockResolvedValue({ ...overview, oAuthEnabled })
    await mountProfile(true)
    await press('MCP 客户端授权')
    await vi.waitFor(() => {
      const url = host.querySelector<HTMLInputElement>(`input[aria-label="${zhCN.mcp.serverUrl}"]`)
      expect(url?.value).toBe(overview.resourceUrl)
    })
    expect(host.textContent?.includes(zhCN.mcp.oauthHint)).toBe(oAuthEnabled)
  })

  it('按选中的工具提示会话策略，仅当次显示和复制令牌', async () => {
    await mountProfile(true)
    expect(api.overview).not.toHaveBeenCalled()
    await press('MCP 客户端授权')
    await vi.waitFor(() => expect(host.textContent).toContain('令牌最长有效 168 小时'))
    expect(button('生成个人令牌')?.disabled).toBe(true)
    await fill('客户端名称', ' Qoder CN ')
    const tool = [...host.querySelectorAll<HTMLElement>('[role="checkbox"]')]
      .find((item) => item.textContent?.includes('inspect_user_permissions'))
    expect(tool).toBeDefined()
    tool!.click()
    await nextTick()
    expect(host.textContent).toContain('令牌最长有效 8 小时')
    expect(host.textContent).toContain('签发时的网页会话')

    const fakeToken = 'synthetic-token-from-test'
    const writeText = vi.spyOn(navigator.clipboard, 'writeText').mockResolvedValue()
    const writeStorage = vi.spyOn(Storage.prototype, 'setItem')
    api.issue.mockResolvedValueOnce({ token: fakeToken, grant })
    await press('生成个人令牌')
    await vi.waitFor(() => expect(host.querySelector<HTMLInputElement>('input[aria-label="个人 MCP 令牌"]')?.value).toBe(fakeToken))
    expect(api.issue).toHaveBeenCalledWith({ clientName: 'Qoder CN', tools: ['inspect_user_permissions'] })
    await press('复制')
    expect(writeText).toHaveBeenCalledWith(fakeToken)

    await press('关闭令牌显示')
    expect(host.querySelector('input[aria-label="个人 MCP 令牌"]')).toBeNull()
    expect(host.textContent).toContain('Qoder CN')
    expect(writeStorage.mock.calls.some(([, value]) => value.includes(fakeToken))).toBe(false)

    api.overview.mockResolvedValue({ ...overview, grants: [grant] })
    await press('MCP 客户端授权')
    await press('MCP 客户端授权')
    await vi.waitFor(() => expect(host.textContent).toContain('Qoder CN'))
    expect(host.querySelector('input[aria-label="个人 MCP 令牌"]')).toBeNull()
  })

  it.each([true, false])('撤销本人授权时保留大整数 ID，当前可用状态为 %s', async (active) => {
    api.overview.mockResolvedValue({ ...overview, grants: [{ ...grant, active, revocable: true }] })
    api.revoke.mockResolvedValue(true)
    await mountProfile(true)
    await press('MCP 客户端授权')
    if (!active) await vi.waitFor(() => expect(host.textContent).toContain('当前不可用'))
    await press('撤销授权')
    await vi.waitFor(() => expect(document.body.textContent).toContain('Qoder CN 将无法继续使用这份授权'))
    await press('确定', document.body)

    await vi.waitFor(() => expect(host.textContent).toContain('已失效'))
    expect(api.revoke).toHaveBeenCalledWith(grant.id)
    expect(button('撤销授权')).toBeUndefined()
  })

  it('分别按路由权限显示管理员查询、单份撤销和全部撤销', async () => {
    const userId = '9223372036854775807'
    api.userGrants.mockResolvedValue([{ ...grant, active: false, revocable: true }])
    api.revokeUserGrant.mockResolvedValue(true)
    api.revokeUserGrants.mockResolvedValue(true)
    const auth = await mountProfile(true, ['GET:/api/v1/sys/mcp/{userid}'])
    await press('MCP 客户端授权')
    await vi.waitFor(() => expect(host.textContent).toContain('管理用户 MCP 授权'))
    expect(button('撤销全部 MCP 授权')).toBeUndefined()
    await fill('用户 ID', userId)
    await press('查询')
    await vi.waitFor(() => expect(host.textContent).toContain(`用户 ${userId} 的授权`))
    expect(api.userGrants).toHaveBeenCalledWith(userId)
    expect(button('撤销授权')).toBeUndefined()

    auth.permissionCodes.push('DELETE:/api/v1/sys/mcp/{userid}/{id}', 'DELETE:/api/v1/sys/mcp/{userid}')
    await press('撤销授权')
    await press('确定', document.body)
    await vi.waitFor(() => expect(api.revokeUserGrant).toHaveBeenCalledWith(userId, grant.id))
    await vi.waitFor(() => expect(host.textContent).toContain('已失效'))

    await press('撤销全部 MCP 授权')
    await press('确定', document.body)
    await vi.waitFor(() => expect(api.revokeUserGrants).toHaveBeenCalledWith(userId))
  })
})
