import { expect, test } from '@playwright/test'
import { enterSystemApp, login } from './helpers'

test('自定义字号即时生效，刷新后表格和新增表单沿用偏好', async ({ page }) => {
  await login(page)
  await enterSystemApp(page)
  await page.goto('/system/user')
  const cell = page.locator('.ant-table tbody td').filter({ hasText: 'superAdmin' }).first()
  await expect(cell).toBeVisible()
  await page.getByRole('button', { name: '系统设置', exact: true }).click()
  const slider = page.getByRole('slider', { name: '字号' })
  await slider.press('End')
  await expect(cell).toHaveCSS('font-size', '20px')
  await slider.press('ArrowLeft')
  await expect(cell).toHaveCSS('font-size', '19px')
  await page.reload()
  await expect(cell).toHaveCSS('font-size', '19px')
  await page.getByRole('button', { name: /新\s*增|Add/i }).click()
  const dialog = page.locator('.ant-modal:visible, .ant-drawer:visible')
  await expect(dialog.locator('input:not([type="file"]):visible').first()).toHaveCSS('font-size', '19px')
})

test('手机分享审批可在窄屏直接调整字号，无需登录', async ({ page }) => {
  await page.setViewportSize({ width: 320, height: 640 })
  await page.addInitScript(() => {
    if (!localStorage.getItem('app')) {
      localStorage.setItem('app', JSON.stringify({ state: { locale: 'en-US' }, version: 0 }))
    }
  })
  await page.route('**/workflow/mobile/envelope*', route => route.fulfill({
    json: {
      code: 0,
      data: {
        state: 'pending',
        pending: {
          definitionName: '差旅报销申请',
          nodeName: 'Escalated reimbursement review and approval',
          attachments: [{ id: 1, originalName: 'receipt.pdf', previewKind: 'pdf', viewUrl: '/receipt.pdf' }],
          starterName: '申请人',
          summaryFields: [{ key: 'reason', label: '出差事由', value: '异地项目验收' }],
          canReturn: true,
        },
      },
    },
  }))
  await page.goto('/m/approve#t=test-abcdefghijklmnopqrstuvwxyz')
  await page.locator('.wf-mob-font summary').click()
  const slider = page.getByRole('slider', { name: 'Font size' })
  await slider.press('End')
  await expect(page.getByText('异地项目验收')).toHaveCSS('font-size', '20px')
  const actions = page.locator('.wf-mob-footer button')
  await expect(actions).toHaveCount(3)
  expect(await actions.evaluateAll(buttons => buttons.every(b => b.scrollWidth <= b.clientWidth))).toBe(true)
  expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(320)
  await page.getByRole('button', { name: 'Approve', exact: true }).click()
  await expect(page.locator('textarea:visible').first()).toHaveCSS('font-size', '20px')
  await page.reload()
  await expect(page.getByText('异地项目验收')).toHaveCSS('font-size', '20px')
})
