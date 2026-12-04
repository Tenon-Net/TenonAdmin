import { test, expect } from '@playwright/test'
import { expectMessage } from './antd'
import { enterSystemApp, login } from './helpers'

test('受限账号只能进入已授权页面,且服务端拒绝未授权接口', async ({ browser, request }) => {
  test.setTimeout(60_000)
  const adminContext = await browser.newContext()
  const adminPage = await adminContext.newPage()
  await login(adminPage)

  const adminToken = await adminPage.evaluate(() => {
    const persisted = JSON.parse(localStorage.getItem('user') ?? '{}')
    return persisted.state.accessToken as string
  })
  const grant = await request.put('/api/v1/sys/role/menu', {
    headers: { Authorization: `Bearer ${adminToken}` },
    data: { roleId: 2, menuIds: [108] },
  })
  expect(grant.ok()).toBeTruthy()
  await adminContext.close()

  // 新上下文保证不会沿用超管的 zustand 内存态、存储或请求中间件令牌。
  const restrictedContext = await browser.newContext()
  const page = await restrictedContext.newPage()
  await login(page, '全部数据', '123456')
  await expect(page).toHaveURL(/\/workbench$/, { timeout: 15_000 })
  await expect(page.locator('.dash-stat-val').first()).toBeVisible({ timeout: 15_000 })
  await expect(page.getByText(/用户管理|User management/i)).toHaveCount(0)

  const restrictedToken = await page.evaluate(() => {
    const persisted = JSON.parse(localStorage.getItem('user') ?? '{}')
    return persisted.state.accessToken as string
  })
  const denied = await request.get('/api/v1/sys/user/page?Current=1&Size=10', {
    headers: { Authorization: `Bearer ${restrictedToken}` },
  })
  expect(denied.status()).toBe(403)

  await page.goto('/system/user')
  await expect(page.getByText('403')).toBeVisible()
  await expect(page.getByText(/没有访问权限|You do not have permission to open this page/)).toBeVisible()
  await expect(page.getByText(/页面不存在|Page not found/)).toHaveCount(0)

  await page.goto('/missing/not-a-page')
  await expect(page.getByText('404')).toBeVisible()
  await expect(page.getByText(/页面不存在|Page not found/)).toBeVisible()
  await restrictedContext.close()
})

test.describe('权限视图与角色对比矩阵', () => {
  test.describe.configure({ mode: 'serial' })

  test('角色矩阵对比 → 未保存切回拦截、批量保存持久化与取消裁剪空目录', async ({ page }) => {
    await login(page)
    await enterSystemApp(page)
    await page.goto('/system/role')
    await expect(page.locator('.ant-table')).toBeVisible({ timeout: 10_000 })

    await page.locator('.ant-segmented-item').filter({ hasText: /矩阵对比视图|Matrix comparison/ }).click()
    const matrixTable = page.locator('.role-matrix-table')
    await expect(matrixTable).toBeVisible({ timeout: 10_000 })

    const roleHeaders = matrixTable.locator('thead th.role-matrix-col-head')
    const headerTexts = await roleHeaders.allInnerTexts()
    const roleColIdx = headerTexts.findIndex((t) => t.includes('本机构数据'))
    expect(roleColIdx, `矩阵列头 [${headerTexts.join(', ')}] 应包含「本机构数据」`).toBeGreaterThanOrEqual(0)

    await page.getByPlaceholder(/过滤菜单名称|Filter menu/).fill('权限视图')
    await expect(matrixTable).toContainText('GET:/api/v1/sys/rbac/insight/overview')

    const catalogRow = matrixTable.locator('tbody tr').filter({
      has: page.locator('.role-matrix-title', { hasText: /^组织管理$/ }),
    })
    const insightRow = matrixTable.locator('tbody tr').filter({
      has: page.locator('.role-matrix-title', { hasText: /^权限视图$/ }),
    })
    const catalogBox = catalogRow.locator('td.role-matrix-cell').nth(roleColIdx).locator('input[type="checkbox"]')
    const insightBox = insightRow.locator('td.role-matrix-cell').nth(roleColIdx).locator('input[type="checkbox"]')

    await insightBox.click()
    await expect(insightBox).toBeChecked()
    await expect(catalogBox).toBeChecked()
    const unsavedBar = page.locator('.role-matrix-unsaved')
    await expect(unsavedBar).toBeVisible()

    // 存在未保存改动时切回列表 → 弹窗拦截，点取消仍停留在矩阵
    await page.locator('.ant-segmented-item').filter({ hasText: /列表视图|List view/ }).click()
    const confirmModal = page.locator('.ant-modal-confirm')
    await expect(confirmModal).toBeVisible({ timeout: 5_000 })
    await expect(confirmModal).toContainText(/矩阵中有未保存的授权修改|You have unsaved matrix changes/)
    await confirmModal.locator('button').filter({ hasText: /取\s*消|Cancel/i }).click()
    await expect(matrixTable).toBeVisible()
    await expect(unsavedBar).toBeVisible()

    // 批量保存并验证切回列表再切回矩阵仍保持已勾选状态
    await unsavedBar.getByRole('button', { name: /保存矩阵变更|Save matrix changes/ }).click()
    await expectMessage(page, /已批量保存|Saved menu grants/)
    await expect(unsavedBar).toBeHidden({ timeout: 5_000 })

    await page.locator('.ant-segmented-item').filter({ hasText: /列表视图|List view/ }).click()
    await expect(page.locator('.ant-table')).toBeVisible({ timeout: 5_000 })
    await page.locator('.ant-segmented-item').filter({ hasText: /矩阵对比视图|Matrix comparison/ }).click()
    await expect(matrixTable).toBeVisible({ timeout: 10_000 })
    await page.getByPlaceholder(/过滤菜单名称|Filter menu/).fill('权限视图')
    await expect(insightBox).toBeChecked()

    // 取消该目录下唯一页面「权限视图」→ 自动裁剪空父目录「组织管理」，保存还原种子数据
    await insightBox.click()
    await expect(insightBox).not.toBeChecked()
    await expect(catalogBox).not.toBeChecked()
    await expect(unsavedBar).toBeVisible()
    await unsavedBar.getByRole('button', { name: /保存矩阵变更|Save matrix changes/ }).click()
    await expect(unsavedBar).toBeHidden({ timeout: 5_000 })
  })

  test('权限视图 → 用户管理穿透、三模式切换、角色动态数据范围与异常检查抽屉', async ({ page }) => {
    await login(page)
    await enterSystemApp(page)
    await page.goto('/system/user')
    await expect(page.locator('.ant-table')).toBeVisible({ timeout: 10_000 })

    const userRow = page.locator('.ant-table-row').filter({ hasText: '本机构数据' })
    await expect(userRow).toHaveCount(1, { timeout: 5_000 })
    await userRow.getByRole('button', { name: /更\s*多|More/i }).click()
    const viewPermOption = page.locator('.ant-dropdown-menu-item').filter({ hasText: /查看权限|View permissions/i })
    await expect(viewPermOption).toBeVisible({ timeout: 3_000 })
    await viewPermOption.click()

    await expect(page).toHaveURL(/\/system\/permission-insight\?focus=user:/, { timeout: 10_000 })
    await expect(page.locator('.pi-pane-title')).toContainText('本机构数据', { timeout: 10_000 })
    await expect(page.locator('.pi-tree-canvas')).toContainText('本机构数据')

    // 切换「查角色」→ 选「本机构数据」→「数据范围」验证动态规则提示而非整树不可见
    await page.locator('.pi-toolbar .ant-segmented-item').filter({ hasText: /查角色|By Role/ }).click()
    await page.locator('.pi-sidebar .pi-list-item').filter({ hasText: '本机构数据' }).click()
    await expect(page.locator('.pi-pane-title')).toContainText('本机构数据')
    await page.locator('.pi-pane-head .ant-segmented-item').filter({ hasText: /数据范围|Data Scope/ }).click()
    await expect(page.locator('.pi-scope-wrap .pi-inline-note')).toContainText(/按持有用户当前所属机构动态生效|Applies dynamically to each holder/)
    await expect(page.locator('.pi-scope-wrap .pi-org-list')).toHaveCount(0)

    // 切换「反查权限」→ 搜索权限码精准选中「权限视图-总览」
    await page.locator('.pi-toolbar .ant-segmented-item').filter({ hasText: /反查权限|By Permission/ }).click()
    await page.locator('.pi-sidebar-head input').fill('GET:/api/v1/sys/rbac/insight/overview')
    await page.locator('.pi-sidebar .pi-menu-node-btn').filter({ hasText: '权限视图-总览' }).click()
    await expect(page.locator('.pi-tree-canvas .pi-root-node')).toContainText('权限视图-总览')
    await expect(page.locator('.pi-tree-canvas .pi-root-node')).toContainText('GET:/api/v1/sys/rbac/insight/overview')

    // 打开右上角「异常检查」抽屉
    await page.locator('.pi-toolbar-actions').getByRole('button', { name: /异常检查|Checks/ }).click()
    const drawer = page.locator('.ant-drawer')
    await expect(drawer).toBeVisible({ timeout: 5_000 })
    await expect(drawer).toContainText(/权限异常检查|Permission Checks/)
  })
})
