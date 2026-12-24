import { expect, test } from '@playwright/test'

/**
 * Live E2E：真实浏览器访问 admin 托管的构建产物，API 直连真实 admin/PostgreSQL。
 *
 * 用户系统已按 ADR 0014 暂缓移除：用例匿名执行，无需凭据。
 * 写操作用例要求 Live 库存在 `测试渠道` 与带 `fixture=live-cancel` 的 pushed 任务夹具。
 */
test.describe('真实后端', () => {
  test('匿名可以打开核心页面', async ({ page }) => {
    await page.goto('/')
    await expect(page.getByRole('heading', { name: '总览' })).toBeVisible()
    await expect(page.getByText('非终态任务')).toBeVisible()

    for (const path of [
      '/api/overview',
      '/api/channels?page=1&pageSize=20',
      '/api/tasks?page=1&pageSize=20',
      '/api/nodes',
      '/api/channel-categories',
    ]) {
      const response = await page.request.get(path)
      expect(response.status(), path).toBe(200)
    }

    await page.getByRole('link', { name: '渠道' }).first().click()
    await expect(page.getByRole('heading', { name: '渠道' })).toBeVisible()

    await page.getByRole('link', { name: '任务' }).first().click()
    await expect(page.getByRole('heading', { name: '任务' })).toBeVisible()

    await page.getByRole('link', { name: '节点' }).first().click()
    await expect(page.getByRole('heading', { name: '节点' })).toBeVisible()
  })

  test('文章与运行保障页面可读取真实接口', async ({ page }) => {
    // 共享 Live 库可能没有文章。仅核对查询与页面，重放写入在隔离库回归。
    for (const path of [
      '/api/articles',
      '/api/article-jobs',
      '/api/article-jobs/history?kind=replay',
      '/api/operations',
    ]) {
      const response = await page.request.get(path)
      expect(response.status(), path).toBe(200)
    }
    await page.goto('/articles')
    await expect(page.getByRole('heading', { name: '文章', exact: true })).toBeVisible()
    await expect(page.getByLabel('关键词')).toBeVisible()
    await page.getByRole('link', { name: '运行保障', exact: true }).first().click()
    await expect(page.getByRole('region', { name: '运行指标' })).toBeVisible()
    await expect(page.getByRole('table', { name: '保留期预览' })).toContainText('测试渠道')
  })

  test('渠道暂停与恢复写入真实后端', async ({ page }) => {
    await page.goto('/channels')
    await expect(page.getByRole('heading', { name: '渠道' })).toBeVisible()

    const row = page.getByRole('row').filter({ hasText: '测试渠道' })
    await expect(row).toBeVisible()

    // 兼容上次失败遗留的 paused 状态：先恢复，再验证暂停/恢复两个写路径。
    let paused = false
    try {
      if (await row.getByRole('button', { name: '恢复' }).isVisible()) {
        await row.getByRole('button', { name: '恢复' }).click()
        await expect(row.getByRole('button', { name: '暂停' })).toBeVisible()
      }

      // 暂停需二次确认（规格 0003）。
      await row.getByRole('button', { name: '暂停' }).click()
      await expect(page.getByRole('dialog', { name: '暂停渠道「测试渠道」' })).toBeVisible()
      await page.getByRole('button', { name: '确认暂停' }).click()
      paused = true
      await expect(row.getByRole('button', { name: '恢复' })).toBeVisible()

      await row.getByRole('button', { name: '恢复' }).click()
      paused = false
      await expect(row.getByRole('button', { name: '暂停' })).toBeVisible()
    } finally {
      // 断言失败时尽力恢复，避免把共享测试渠道留在 paused。
      if (paused) {
        await row
          .getByRole('button', { name: '恢复' })
          .click()
          .catch(() => undefined)
      }
    }
  })

  test('取消真实 pushed 任务', async ({ page }) => {
    const listResponse = await page.request.get('/api/tasks?page=1&pageSize=100&status=pushed')
    expect(listResponse.status()).toBe(200)
    const list = (await listResponse.json()) as {
      items: Array<{ id: number; taskDetailJson: string }>
    }
    const task = list.items.find((item) => item.taskDetailJson.includes('live-cancel'))
    expect(task, 'Live 库需要带 fixture=live-cancel 的 pushed 任务夹具').toBeTruthy()

    await page.goto(`/tasks?status=pushed&task=${task?.id}`)
    await expect(page.getByRole('dialog')).toBeVisible()
    await page.getByRole('button', { name: '确认取消' }).click()
    await expect(page.getByRole('dialog')).toBeHidden()

    await expect
      .poll(async () => {
        const response = await page.request.get('/api/tasks?page=1&pageSize=100&status=cancelled')
        if (response.status() !== 200) {
          return false
        }
        const body = (await response.json()) as { items: Array<{ id: number }> }
        return body.items.some((item) => item.id === task?.id)
      })
      .toBe(true)
  })
})
