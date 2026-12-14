import { test, expect } from '@playwright/test'

/** 门禁冒烟：用户系统暂缓期间控制台匿名直达（ADR 0014）。 */
test('控制台匿名可访问且无登录入口', async ({ page }) => {
  await page.route('**/api/overview', (route) =>
    route.fulfill({
      status: 200,
      contentType: 'application/json',
      body: JSON.stringify({
        generatedAt: '2026-11-10T12:00:00Z',
        channels: { total: 0, active: 0, paused: 0, retired: 0 },
        tasks: { total: 0, byStatus: {} },
        nodes: { total: 0, online: 0, offline: 0 },
        recentFailures: [],
      }),
    }),
  )

  await page.goto('/')

  await expect(page.getByRole('heading', { name: '总览' })).toBeVisible()
  expect(page.url()).not.toContain('/login')
  await expect(page.getByRole('button', { name: '退出登录' })).toHaveCount(0)
})
