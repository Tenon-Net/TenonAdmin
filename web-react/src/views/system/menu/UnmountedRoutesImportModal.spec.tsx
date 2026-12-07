import { describe, it, expect, beforeEach, afterEach, vi } from 'vitest'
import { render, screen, cleanup, fireEvent, waitFor } from '@testing-library/react'
import { App as AntdApp } from 'antd'
import '@/locales'
import { menuApi } from '@/api'
import { useAuthStore } from '@/stores/auth'
import { MenuType, type MenuTreeNode } from '@/types/menu'
import type { PermissionRouteItem } from '@/types/api'
import { UnmountedRoutesImportModal } from './UnmountedRoutesImportModal'

const TREE: MenuTreeNode[] = [
  {
    id: 100,
    parentId: 0,
    type: MenuType.Catalog,
    title: '业务中心',
    permission: '',
    sort: 1,
    enabled: true,
    moduleId: 2,
    path: null,
    component: null,
    icon: null,
    visible: true,
    children: [
      {
        id: 101,
        parentId: 100,
        type: MenuType.Menu,
        title: '客户管理',
        permission: '',
        sort: 1,
        enabled: true,
        moduleId: null,
        path: '/biz/customers',
        component: 'biz/customers/index',
        icon: null,
        visible: true,
        children: [],
      },
      {
        id: 102,
        parentId: 100,
        type: MenuType.Menu,
        title: '订单管理',
        permission: '',
        sort: 2,
        enabled: true,
        moduleId: null,
        path: '/biz/orders',
        component: 'biz/orders/index',
        icon: null,
        visible: true,
        children: [],
      },
    ],
  },
]

const ROUTES: PermissionRouteItem[] = [
  { code: 'GET:/api/v1/biz/customers/page', method: 'GET', path: '/api/v1/biz/customers/page' },
  { code: 'GET:/api/v1/biz/orders/page', method: 'GET', path: '/api/v1/biz/orders/page' },
  { code: 'POST:/api/v1/biz/orders/add', method: 'POST', path: '/api/v1/biz/orders/add' },
]

const onOpenChange = vi.fn()
const onImported = vi.fn()

function mountModal() {
  return render(
    <AntdApp>
      <UnmountedRoutesImportModal
        open
        onOpenChange={onOpenChange}
        tree={TREE}
        routes={ROUTES}
        onImported={onImported}
      />
    </AntdApp>,
  )
}

beforeEach(() => {
  onOpenChange.mockReset()
  onImported.mockReset()
  vi.spyOn(menuApi, 'add').mockResolvedValue(201)
  vi.spyOn(menuApi, 'batchAdd').mockResolvedValue([201, 202])
  useAuthStore.setState({ isSuperAdmin: true, permissionsLoaded: true, permissionCodes: [] })
})

afterEach(() => {
  cleanup()
  useAuthStore.setState({ isSuperAdmin: false, permissionsLoaded: false, permissionCodes: [] })
  vi.restoreAllMocks()
})

describe('UnmountedRoutesImportModal', () => {
  it('切换前缀时清空跨前缀勾选项并按新前缀推荐页提交', async () => {
    mountModal()
    // 字典序首个前缀为 /api/v1/biz/customers，初始默认只显示并勾选该组
    expect(await screen.findByText('/api/v1/biz/customers/page')).toBeTruthy()
    expect(screen.queryByText('/api/v1/biz/orders/page')).toBeNull()

    // 切换到第二个前缀 /api/v1/biz/orders
    const prefixBox = screen.getAllByRole('combobox')[0]
    fireEvent.mouseDown(prefixBox.closest('.ant-select-selector') ?? prefixBox.closest('.ant-select') ?? prefixBox)
    fireEvent.click(await screen.findByText('/api/v1/biz/orders (2)'))

    expect(await screen.findByText('/api/v1/biz/orders/page')).toBeTruthy()
    fireEvent.click(screen.getByRole('button', { name: /保\s*存/ }))

    await waitFor(() => expect(menuApi.batchAdd).toHaveBeenCalledTimes(1))
    const submitted = vi.mocked(menuApi.batchAdd).mock.calls[0][0]
    expect(submitted).toHaveLength(2)
    expect(submitted.every((i) => i.parentId === 102)).toBe(true)
    expect(submitted.map((i) => i.permission)).toEqual([
      'GET:/api/v1/biz/orders/page',
      'POST:/api/v1/biz/orders/add',
    ])
    expect(onImported).toHaveBeenCalledTimes(1)
  })

  it('仅有单条 add 权限且导入中途失败时剔除已成功项并刷新树，重试不再重复创建', async () => {
    useAuthStore.setState({
      isSuperAdmin: false,
      permissionsLoaded: true,
      permissionCodes: ['GET:/api/v1/sys/menu/routes', 'POST:/api/v1/sys/menu/add'],
    })
    vi.mocked(menuApi.add)
      .mockResolvedValueOnce(301)
      .mockRejectedValueOnce(new Error('network'))
      .mockResolvedValueOnce(302)

    mountModal()
    const prefixBox = screen.getAllByRole('combobox')[0]
    fireEvent.mouseDown(prefixBox.closest('.ant-select-selector') ?? prefixBox.closest('.ant-select') ?? prefixBox)
    fireEvent.click(await screen.findByText('/api/v1/biz/orders (2)'))

    expect(await screen.findByText('/api/v1/biz/orders/page')).toBeTruthy()
    fireEvent.click(screen.getByRole('button', { name: /保\s*存/ }))

    await waitFor(() => expect(menuApi.add).toHaveBeenCalledTimes(2))
    expect(onImported).toHaveBeenCalledTimes(1)
    // 第一条成功项应从待建列表移除，失败的第二条保留
    await waitFor(() => expect(screen.queryByText('/api/v1/biz/orders/page')).toBeNull())
    expect(screen.getByText('/api/v1/biz/orders/add')).toBeTruthy()

    // 再次保存应只重试剩余未成功项
    fireEvent.click(screen.getByRole('button', { name: /保\s*存/ }))
    await waitFor(() => expect(menuApi.add).toHaveBeenCalledTimes(3))
    expect(vi.mocked(menuApi.add).mock.calls[2][0].permission).toBe('POST:/api/v1/biz/orders/add')
    expect(onImported).toHaveBeenCalledTimes(2)
  })

  it('排序输入小数或失焦清空时仍提交合法非负整数', async () => {
    mountModal()
    expect(await screen.findByText('/api/v1/biz/customers/page')).toBeTruthy()

    const sortInput = screen.getByRole('spinbutton')
    fireEvent.change(sortInput, { target: { value: '1.5' } })
    fireEvent.blur(sortInput)
    fireEvent.click(screen.getByRole('button', { name: /保\s*存/ }))

    await waitFor(() => expect(menuApi.batchAdd).toHaveBeenCalledTimes(1))
    const submitted = vi.mocked(menuApi.batchAdd).mock.calls[0][0]
    expect(Number.isInteger(submitted[0].sort)).toBe(true)
    expect(submitted[0].sort).toBeGreaterThanOrEqual(0)
  })

  it('目标页面下拉只列出 Menu 页面节点，不包含目录节点但保留层级路径', async () => {
    mountModal()
    expect(await screen.findByText('/api/v1/biz/customers/page')).toBeTruthy()

    const parentBox = screen.getAllByRole('combobox')[1]
    fireEvent.mouseDown(parentBox.closest('.ant-select-selector') ?? parentBox.closest('.ant-select') ?? parentBox)

    expect(await screen.findByText('业务中心 / 订单管理')).toBeTruthy()
    const optionLabels = Array.from(document.querySelectorAll('.ant-select-item-option-content')).map((el) => el.textContent)
    expect(optionLabels).toEqual(['业务中心 / 客户管理', '业务中心 / 订单管理'])
    expect(optionLabels).not.toContain('业务中心')
  })
})
