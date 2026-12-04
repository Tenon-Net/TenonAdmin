import { test, expect, type Page } from '@playwright/test'
import { login as loginAs, enterApp, enterFirstAppIfNeeded, sidebarLeafNames, expectAppMessage, SYSTEM_APP, ADMIN_ACCOUNT, ADMIN_PASSWORD } from './helpers'

/**
 * RBAC 权限端到端测试:验证角色-菜单授权 + 角色-用户授权的完整流程。
 *
 * 前置:
 * - 后端在 :5100 运行,数据库包含种子数据(5 个 scope_* 用户/角色,密码 123456)
 * - 种子角色初始状态:未授权任何菜单(仅有用户↔角色 + 数据范围关联)
 * - 前端在 :5173 运行
 *
 * 注意:测试会修改数据库(给角色授权菜单/用户),适合在开发库上跑。
 */

const SEED_PASSWORD = '123456'

// ── helpers ──────────────────────────────────────────────────────

async function logout(page: Page) {
  await page.evaluate(() => localStorage.clear())
  await page.goto('/login')
  await expect(page).toHaveURL(/\/login/, { timeout: 5_000 })
}

/** 导航到角色管理页。 */
async function gotoRolePage(page: Page) {
  await page.goto('/system/role')
  await expect(page.locator('.n-data-table')).toBeVisible({ timeout: 10_000 })
}

/** 在角色列表中找到指定角色行的"更多"按钮并点击。 */
async function clickRoleMoreButton(page: Page, roleName: string) {
  // 授权用户抽屉里的用户行也可能含角色名(种子用户「仅本人数据」),必须落到带「更多」的角色表行。
  const row = page.locator('.n-data-table-tr').filter({ hasText: roleName }).filter({ hasText: /更多|More/i })
  await expect(row).toHaveCount(1, { timeout: 5_000 })
  await expect(row).toBeVisible()
  await row.getByText(/更多|More/i).click()
}

/** FormContainer 可能是 modal 或 drawer,返回当前可见的容器。 */
function formContainer(page: Page) {
  return page.locator('.n-drawer, .n-modal')
}

// ── tests ────────────────────────────────────────────────────────

test.describe('RBAC 权限', () => {
  test.describe.configure({ mode: 'serial' })

  test('超管给角色授权菜单 → 该用户登录后只看到被授权的菜单', async ({ page }) => {
    // ① 超管登录,进角色管理
    await loginAs(page, ADMIN_ACCOUNT, ADMIN_PASSWORD)
    // /system/* 只挂在「系统」应用下,不能指望登录后碰巧落在那儿(默认应用是全局可变状态)
    await enterApp(page, SYSTEM_APP)
    await gotoRolePage(page)

    // ② 给"全部数据"角色授权菜单
    await clickRoleMoreButton(page, '全部数据')
    // NDropdown 渲染到 body 的 popover 里,等它出现
    const menuItem = page.locator('.n-dropdown-option').filter({ hasText: /授权菜单|Grant menus/ })
    await expect(menuItem).toBeVisible({ timeout: 3_000 })
    await menuItem.click()

    // 等容器打开,GrantMenuTable 渲染
    const drawer = formContainer(page)
    await expect(drawer).toBeVisible({ timeout: 5_000 })
    // GrantMenuTable 渲染需要等 API 返回菜单树
    await expect(drawer.locator('.grant-grid')).toBeVisible({ timeout: 10_000 })
    await page.waitForTimeout(500) // 等 checkbox 渲染完毕

    // 勾选"组织管理"目录(级联选中其下所有菜单+按钮)——幂等:已勾则跳过
    const orgCatalog = drawer.locator('.col-catalog').filter({ hasText: '组织管理' })
    await expect(orgCatalog).toBeVisible({ timeout: 5_000 })
    const checkbox = orgCatalog.locator('.n-checkbox')
    const isChecked = await checkbox.evaluate((el) => el.classList.contains('n-checkbox--checked'))
    if (!isChecked) await checkbox.click()

    // 保存
    await drawer.getByText(/保存|Save/i).click()
    await expectAppMessage(page, /授权已保存|Grants saved/)

    // ③ 退出,以 scope_all 用户重新登录
    await logout(page)
    await loginAs(page, '全部数据', SEED_PASSWORD)
    await enterFirstAppIfNeeded(page)

    // ④ 验证侧边菜单
    const menus = await sidebarLeafNames(page)
    expect(menus.length, '应至少看到组织管理下的菜单').toBeGreaterThan(0)

    // 组织管理下的菜单应当可见
    const hasOrgMenu = menus.some((m) => /机构管理|用户管理|角色管理/.test(m))
    expect(hasOrgMenu, `菜单列表 [${menus.join(', ')}] 应包含组织管理下的子菜单`).toBe(true)
  })

  test('未授权菜单的用户 → 连应用都进不去,停在门户空态', async ({ page }) => {
    // scope_self 角色未被授权任何菜单。
    //
    // 这条原本断的是「侧边菜单 <= 1 项」,而那是一句**恒真**的话:零授权用户在
    // `MenuService.ComputeMyModulesAsync` 里因 grantedMenuIds 为空直接拿到 0 个应用,
    // 于是 `useModule().enterInitial()` 走 chooser 分支,人停在 /module ——**根本没有侧边栏**,
    // 数出来永远是 0。菜单过滤坏成什么样它都绿。改成断言它实际发生的事。
    await loginAs(page, '仅本人数据', SEED_PASSWORD)

    await expect(page, '零授权用户不应进入任何应用').toHaveURL(/\/module/)
    await expect(page.locator('.n-empty')).toBeVisible()
    await expect(page.locator('.n-empty')).toContainText(/暂无可访问的应用|No accessible/)
    // 这里原本还数了一句 `.card` 为 0。删掉:空态与卡片网格在 `views/module/index.vue` 里是
    // `v-if/v-else` 两个互斥分支,断到空态可见就已经蕴含零卡片;而按类名数「不存在」是典型的空转候选
    // ——`.card` 改个名或门户换个容器,它就永远绿。留强的那条正向断言即可。
  })

  test('授权用户 → UserPicker 种子关联正确回显', async ({ page }) => {
    await loginAs(page, ADMIN_ACCOUNT, ADMIN_PASSWORD)
    // /system/* 只挂在「系统」应用下,不能指望登录后碰巧落在那儿(默认应用是全局可变状态)
    await enterApp(page, SYSTEM_APP)
    await gotoRolePage(page)

    // 找"本机构数据"角色 → 授权用户
    await clickRoleMoreButton(page, '本机构数据')
    const item = page.locator('.n-dropdown-option').filter({ hasText: /授权用户|Grant users/ })
    await expect(item).toBeVisible({ timeout: 3_000 })
    await item.click()

    const picker = formContainer(page)
    await expect(picker).toBeVisible({ timeout: 5_000 })

    // 右面板"已选"区应有 1 个种子用户(scope_org)
    const selectedItems = picker.locator('.selected-item')
    await expect(selectedItems).toHaveCount(1, { timeout: 5_000 })
  })

  test('授权用户 → 添加用户 → 保存 → 回显 → 还原', async ({ page }) => {
    await loginAs(page, ADMIN_ACCOUNT, ADMIN_PASSWORD)
    // /system/* 只挂在「系统」应用下,不能指望登录后碰巧落在那儿(默认应用是全局可变状态)
    await enterApp(page, SYSTEM_APP)
    await gotoRolePage(page)

    // ① 打开"仅本人数据"角色的 UserPicker
    await clickRoleMoreButton(page, '仅本人数据')
    const item = page.locator('.n-dropdown-option').filter({ hasText: /授权用户|Grant users/ })
    await expect(item).toBeVisible({ timeout: 3_000 })
    await item.click()

    const picker = formContainer(page)
    await expect(picker).toBeVisible({ timeout: 5_000 })
    await page.waitForTimeout(500)

    // 记录初始已选数
    const initialCount = await picker.locator('.selected-item').count()

    // ② 在中间面板找"超级管理员"行,点"添加"按钮
    const adminRow = picker.locator('.n-data-table-tr').filter({ hasText: '超级管理员' })
    await expect(adminRow).toBeVisible({ timeout: 5_000 })
    await adminRow.locator('button').filter({ hasText: /添加|Add/ }).click()

    // 右面板应多出一条
    await expect(picker.locator('.selected-item')).toHaveCount(initialCount + 1, { timeout: 3_000 })

    // ③ 保存
    const confirmBtn = picker.locator('button').filter({ hasText: /确定|Confirm/ })
    await confirmBtn.click()
    await expectAppMessage(page, /用户授权已保存|User grants saved/)
    await expect(picker).toBeHidden({ timeout: 5_000 })

    // ④ 重新打开验证回显
    await clickRoleMoreButton(page, '仅本人数据')
    const item2 = page.locator('.n-dropdown-option').filter({ hasText: /授权用户|Grant users/ })
    await expect(item2).toBeVisible({ timeout: 3_000 })
    await item2.click()

    const picker2 = formContainer(page)
    await expect(picker2).toBeVisible({ timeout: 5_000 })
    await page.waitForTimeout(500)
    await expect(picker2.locator('.selected-item')).toHaveCount(initialCount + 1, { timeout: 5_000 })

    // ⑤ 清理:移除刚加的"超级管理员",保存还原
    const adminItem = picker2.locator('.selected-item').filter({ hasText: '超级管理员' })
    await adminItem.locator('button').click()
    await expect(picker2.locator('.selected-item')).toHaveCount(initialCount, { timeout: 3_000 })
    const confirmBtn2 = picker2.locator('button').filter({ hasText: /确定|Confirm/ })
    await confirmBtn2.click()
    await expectAppMessage(page, /用户授权已保存|User grants saved/)
  })

  test('角色矩阵对比 → 未保存切回拦截、批量保存持久化与取消裁剪空目录', async ({ page }) => {
    await loginAs(page, ADMIN_ACCOUNT, ADMIN_PASSWORD)
    await enterApp(page, SYSTEM_APP)
    await gotoRolePage(page)

    await page.getByRole('button', { name: /矩阵对比视图|Matrix comparison/ }).click()
    const matrixTable = page.locator('.matrix-table')
    await expect(matrixTable).toBeVisible({ timeout: 10_000 })

    // 定位「本机构数据」列下标，避免硬编码角色序号
    const roleHeaders = matrixTable.locator('thead th.role-col-head')
    const headerTexts = await roleHeaders.allInnerTexts()
    const roleColIdx = headerTexts.findIndex((t) => t.includes('本机构数据'))
    expect(roleColIdx, `矩阵列头 [${headerTexts.join(', ')}] 应包含「本机构数据」`).toBeGreaterThanOrEqual(0)

    await page.getByPlaceholder(/过滤菜单名称|Filter menu/).fill('权限视图')
    await expect(matrixTable).toContainText('GET:/api/v1/sys/rbac/insight/overview')

    const catalogRow = matrixTable.locator('tbody tr').filter({
      has: page.locator('.menu-title-text', { hasText: /^组织管理$/ }),
    })
    const insightRow = matrixTable.locator('tbody tr').filter({
      has: page.locator('.menu-title-text', { hasText: /^权限视图$/ }),
    })
    const catalogBox = catalogRow.locator('td.check-cell').nth(roleColIdx).locator('.n-checkbox')
    const insightBox = insightRow.locator('td.check-cell').nth(roleColIdx).locator('.n-checkbox')

    // 勾选「权限视图」自动级联选中父目录「组织管理」，并触发未保存变更栏
    await insightBox.click()
    await expect(insightBox).toHaveAttribute('aria-checked', 'true')
    await expect(catalogBox).toHaveAttribute('aria-checked', 'true')
    const unsavedBar = page.locator('.unsaved-float')
    await expect(unsavedBar).toBeVisible()

    // 存在未保存改动时切回列表 → 弹窗拦截，点取消仍停留在矩阵
    await page.getByRole('button', { name: /列表视图|List view/ }).click()
    const confirmDialog = page.locator('.n-dialog')
    await expect(confirmDialog).toBeVisible({ timeout: 5_000 })
    await expect(confirmDialog).toContainText(/矩阵中有未保存的授权修改|You have unsaved matrix changes/)
    await confirmDialog.locator('button').filter({ hasText: /取消|Cancel/ }).click()
    await expect(matrixTable).toBeVisible()
    await expect(unsavedBar).toBeVisible()

    // 批量保存并验证切回列表再切回矩阵仍保持已勾选状态
    await unsavedBar.getByRole('button', { name: /保存矩阵变更|Save matrix changes/ }).click()
    await expectAppMessage(page, /已批量保存|Saved menu grants/)
    await expect(unsavedBar).toBeHidden({ timeout: 5_000 })

    await page.getByRole('button', { name: /列表视图|List view/ }).click()
    await expect(page.locator('.n-data-table')).toBeVisible({ timeout: 5_000 })
    await page.getByRole('button', { name: /矩阵对比视图|Matrix comparison/ }).click()
    await expect(matrixTable).toBeVisible({ timeout: 10_000 })
    await page.getByPlaceholder(/过滤菜单名称|Filter menu/).fill('权限视图')
    await expect(insightBox).toHaveAttribute('aria-checked', 'true')

    // 取消该目录下唯一页面「权限视图」→ 自动裁剪空父目录「组织管理」，保存还原种子数据
    await insightBox.click()
    await expect(insightBox).toHaveAttribute('aria-checked', 'false')
    await expect(catalogBox).toHaveAttribute('aria-checked', 'false')
    await expect(unsavedBar).toBeVisible()
    await unsavedBar.getByRole('button', { name: /保存矩阵变更|Save matrix changes/ }).click()
    await expectAppMessage(page, /已批量保存|Saved menu grants/)
    await expect(unsavedBar).toBeHidden({ timeout: 5_000 })
  })

  test('权限视图 → 用户管理穿透、三模式切换、角色动态数据范围与异常检查抽屉', async ({ page }) => {
    await loginAs(page, ADMIN_ACCOUNT, ADMIN_PASSWORD)
    await enterApp(page, SYSTEM_APP)
    await page.goto('/system/user')
    await expect(page.locator('.n-data-table')).toBeVisible({ timeout: 10_000 })

    const userRow = page.locator('.n-data-table-tr').filter({ hasText: '本机构数据' }).filter({ hasText: /更多|More/i })
    await expect(userRow).toHaveCount(1, { timeout: 5_000 })
    await userRow.getByText(/更多|More/i).click()
    const viewPermOption = page.locator('.n-dropdown-option').filter({ hasText: /查看权限|View permissions/i })
    await expect(viewPermOption).toBeVisible({ timeout: 3_000 })
    await viewPermOption.click()

    await expect(page).toHaveURL(/\/system\/permission-insight\?focus=user:/, { timeout: 10_000 })
    await expect(page.locator('.pane-title')).toContainText('本机构数据', { timeout: 10_000 })
    await expect(page.locator('.tree-canvas')).toContainText('本机构数据')

    // 切换「查角色」→ 选「本机构数据」→「数据范围」验证动态规则提示而非整树不可见
    await page.locator('.mode-switch').getByRole('button', { name: /查角色|By Role/ }).click()
    await page.locator('.target-sidebar .list-item').filter({ hasText: '本机构数据' }).click()
    await expect(page.locator('.pane-title')).toContainText('本机构数据')
    await page.locator('.view-tabs').getByText(/数据范围|Data Scope/).click()
    await expect(page.locator('.scope-wrap .inline-note')).toContainText(/按持有用户当前所属机构动态生效|Applies dynamically to each holder/)
    await expect(page.locator('.scope-wrap .org-list')).toHaveCount(0)

    // 切换「反查权限」→ 搜索权限码精准选中「权限视图-总览」
    await page.locator('.mode-switch').getByRole('button', { name: /反查权限|By Permission/ }).click()
    await page.locator('.target-sidebar .sidebar-head input').fill('GET:/api/v1/sys/rbac/insight/overview')
    await page.locator('.target-sidebar .menu-node-btn').filter({ hasText: '权限视图-总览' }).click()
    await expect(page.locator('.tree-canvas .root-node')).toContainText('权限视图-总览')
    await expect(page.locator('.tree-canvas .root-node')).toContainText('GET:/api/v1/sys/rbac/insight/overview')

    // 打开右上角「异常检查」抽屉
    await page.locator('.toolbar-actions').getByRole('button', { name: /异常检查|Checks/ }).click()
    const drawer = page.locator('.n-drawer')
    await expect(drawer).toBeVisible({ timeout: 5_000 })
    await expect(drawer).toContainText(/权限异常检查|Permission Checks/)
  })
})
