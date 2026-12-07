import { expect, test, type Page } from '@playwright/test'
import { enterSystemApp, expectAppMessage, login } from './helpers'

async function createTestPngBuffer(page: Page, width = 200, height = 100): Promise<Buffer> {
  const bytes = await page.evaluate(
    async ({ w, h }) => {
      const canvas = document.createElement('canvas')
      canvas.width = w
      canvas.height = h
      const ctx = canvas.getContext('2d')!
      ctx.fillStyle = '#0052D4'
      ctx.fillRect(0, 0, w, h)
      const blob = await new Promise<Blob>((resolve) => canvas.toBlob((b) => resolve(b!), 'image/png'))
      return Array.from(new Uint8Array(await blob.arrayBuffer()))
    },
    { w: width, h: height },
  )
  return Buffer.from(bytes)
}

test('个人资料与用户表单支持头像 Canvas 裁剪上传、灯箱预览及真实 DOMPurify 主路径消毒', async ({ page }) => {
  test.setTimeout(60_000)
  const consoleErrors: string[] = []
  page.on('console', (msg) => {
    if (msg.type() === 'error') consoleErrors.push(msg.text())
  })
  page.on('pageerror', (err) => consoleErrors.push(err.message))

  await login(page)
  await enterSystemApp(page)

  // 1) 真实 Chromium 下验证 DOMPurify 主路径处于激活状态且拦截 XSS / 危险协议
  const sanitizerCheck = await page.evaluate(async () => {
    const mod = await import('/src/components/RichTextEditor/sanitizeHtml.ts')
    const dirty = [
      '<p onclick="alert(1)">ok</p>',
      '<script>window.__xss=1</script>',
      '<a href="javascript:alert(1)" target="_BLANK">bad</a>',
      '<a href="https://tenon.dev" target="_BLANK">good</a>',
      '<img src="DATA:image/svg+xml,<svg onload=alert(1)>">',
      '<img src="/api/v1/sys/file/1/view?sig=ok" alt="ok" width="120" height="80">',
      '<ol start="3"><li>third</li></ol><p start="9" width="200">p</p>',
    ].join('')
    return {
      active: mod.isDomPurifyActive(),
      clean: mod.sanitizeRichHtml(dirty),
      spacedUrl: mod.isSafeLinkUrl('h t t p s : //example.com'),
    }
  })
  expect(sanitizerCheck.active).toBe(true)
  expect(sanitizerCheck.spacedUrl).toBe(false)
  expect(sanitizerCheck.clean).toContain('ok')
  expect(sanitizerCheck.clean).not.toContain('<script')
  expect(sanitizerCheck.clean).not.toContain('onclick')
  expect(sanitizerCheck.clean).not.toContain('javascript:')
  expect(sanitizerCheck.clean).not.toContain('DATA:image')
  expect(sanitizerCheck.clean).toContain('rel="noopener noreferrer"')
  expect(sanitizerCheck.clean).toContain('width="120"')
  expect(sanitizerCheck.clean).not.toContain('width="200"')
  expect(sanitizerCheck.clean).toContain('<ol start="3">')
  expect(sanitizerCheck.clean).not.toContain('start="9"')

  // 2) 个人资料页头像裁剪、旋转、上传、灯箱与持久化
  await page.goto('/personal/profile')
  const fileInput = page.locator('.tenon-image-upload input[type="file"]')
  await expect(fileInput).toBeAttached({ timeout: 10_000 })
  await expect(page.getByPlaceholder(/^(姓名|Name)$/)).not.toHaveValue('', { timeout: 10_000 })

  const pngBuf = await createTestPngBuffer(page, 200, 100)
  await fileInput.setInputFiles({ name: 'sample-rect.png', mimeType: 'image/png', buffer: pngBuf })

  const cropModal = page.locator('.tenon-crop-modal')
  await expect(cropModal).toBeVisible({ timeout: 5_000 })
  await expect(cropModal.locator('.crop-source')).toBeVisible()

  await cropModal.getByRole('button', { name: /向右旋转|Rotate Right/i }).click()
  const uploadPromise = page.waitForResponse(
    (resp) => resp.url().includes('/api/v1/sys/file/upload') && resp.request().method() === 'POST',
  )
  await cropModal.getByRole('button', { name: /确认裁剪|Crop & Upload/i }).click()
  const uploadResp = await uploadPromise
  expect(uploadResp.status()).toBe(200)
  await expect(cropModal).toBeHidden({ timeout: 5_000 })

  const avatarImg = page.locator('.avatar-preview-btn img')
  await expect(avatarImg).toHaveAttribute('src', /\/api\/v1\/sys\/file\/.+\/view/, { timeout: 5_000 })
  await expect.poll(() => avatarImg.evaluate((el: HTMLImageElement) => el.naturalWidth > 0)).toBe(true)

  // 打开灯箱并确认原图可见
  await page.locator('.avatar-preview-btn').click()
  const lightboxImg = page.locator('.lightbox-img')
  await expect(lightboxImg).toBeVisible({ timeout: 5_000 })
  await expect.poll(() => lightboxImg.evaluate((el: HTMLImageElement) => el.naturalWidth > 0)).toBe(true)
  await page.keyboard.press('Escape')
  await expect(lightboxImg).toBeHidden({ timeout: 5_000 })

  // 保存并刷新验证持久化
  await page.getByRole('button', { name: /保\s*存|Save/i }).click()
  await expectAppMessage(page, /资料已更新|已保存|保存成功|Saved|updated/i)
  await page.reload()
  await expect(page.locator('.avatar-preview-btn img')).toHaveAttribute('src', /\/api\/v1\/sys\/file\/.+\/view/, {
    timeout: 10_000,
  })
  await expect.poll(() => page.locator('.avatar-preview-btn img').evaluate((el: HTMLImageElement) => el.naturalWidth > 0)).toBe(true)

  // 清理测试头像保持超管状态干净
  await page.getByRole('button', { name: /移除|Remove/i }).click()
  await page.getByRole('button', { name: /保\s*存|Save/i }).click()
  await expectAppMessage(page, /资料已更新|已保存|保存成功|Saved|updated/i)

  // 3) 用户管理新增表单内圆形头像裁剪弹窗
  await page.goto('/system/user')
  await expect(page.locator('.n-data-table')).toBeVisible({ timeout: 10_000 })
  await page.getByRole('button', { name: /新\s*增|Add/i }).click()
  const userModal = page.locator('.n-drawer, .n-modal:not(.tenon-crop-modal)').first()
  await expect(userModal).toBeVisible({ timeout: 5_000 })
  await userModal.locator('.tenon-image-upload input[type="file"]').setInputFiles({
    name: 'user-avatar.png',
    mimeType: 'image/png',
    buffer: pngBuf,
  })
  await expect(page.locator('.tenon-crop-modal')).toBeVisible({ timeout: 5_000 })
  await page.locator('.tenon-crop-modal').getByRole('button', { name: /取\s*消|Cancel/i }).click()
  await expect(page.locator('.tenon-crop-modal')).toBeHidden({ timeout: 5_000 })
  await expect(userModal).toBeVisible()

  expect(consoleErrors).toEqual([])
})
