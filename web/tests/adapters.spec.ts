import { test, expect } from '@playwright/test'

const feed = {
  code: 'news&brief',
  name: '新闻快讯',
  type: 'source',
  parserCode: 'brief.parser',
  description: '栏目参数说明',
  updateTime: '2026-12-10T03:00:00Z',
  channels: [{ id: 17, channelName: '早间快讯', asSource: true, asDetail: true }],
  supportingNodeIds: ['ae089dd2-8014-4d6a-84e5-9bdc00c17ca5'],
}
const article = {
  ...feed,
  code: 'article',
  name: '新闻正文',
  type: 'detail',
  parserCode: 'article.parser',
  channels: [],
  supportingNodeIds: [],
}

test('目录筛选、节点明细、关联渠道与编码跳转', async ({ page }) => {
  await page.route('**/api/crawler-adapters/catalog', (route) => {
    expect(route.request().method()).toBe('GET')
    return route.fulfill({ json: { onlineCount: 3, reportedCount: 2, items: [feed, article] } })
  })
  await page.route('**/api/channels/17', (route) =>
    route.fulfill({
      json: {
        id: 17,
        channelName: '早间快讯',
        categoryId: 1,
        sourceAdapter: feed.code,
        detailAdapter: feed.code,
        status: 'active',
        writeMode: 'overwrite',
        retentionDays: null,
        scheduleJson: '{}',
        extraJson: '{}',
        createTime: feed.updateTime,
        updateTime: feed.updateTime,
      },
    }),
  )
  await page.goto('/adapters')
  await expect(page.getByRole('heading', { name: '适配器目录' })).toBeVisible()
  await expect(page.getByText('能力未确认')).toBeVisible()
  await page.getByRole('button', { name: '列表', exact: true }).click()
  await expect(page.getByText('新闻正文')).toHaveCount(0)
  await page.getByRole('button', { name: '全部', exact: true }).click()
  await page.getByRole('searchbox').fill('BRIEF.parser')
  await expect(page.getByText('新闻正文')).toHaveCount(0)
  await page.getByRole('button', { name: '查看详情' }).click()
  const drawer = page.getByRole('dialog', { name: '新闻快讯' })
  await expect(drawer.getByText('栏目参数说明')).toBeVisible()
  await expect(drawer.getByText(feed.supportingNodeIds[0])).toBeVisible()
  await expect(drawer.getByText(/1 个在线节点未上报能力/)).toBeVisible()
  await expect(drawer.getByRole('link', { name: /早间快讯/ })).toHaveCount(1)
  await drawer.getByRole('link', { name: /早间快讯/ }).click()
  await expect(page.getByRole('heading', { name: '早间快讯' })).toBeVisible()
  await page.getByRole('link', { name: feed.code }).first().click()
  await expect(page).toHaveURL(/code=news%26brief/)
  await expect(drawer).toBeVisible()
  await page.keyboard.press('Escape')
  await expect(drawer).toHaveCount(0)
  await page.setViewportSize({ width: 375, height: 760 })
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true)
})

test('目录接口失败允许重试，空清单给出登记指引', async ({ page }) => {
  let reads = 0
  await page.route('**/api/crawler-adapters/catalog', (route) =>
    ++reads === 1
      ? route.fulfill({ status: 400, json: { error: 'validation', message: '目录不可用' } })
      : route.fulfill({ json: { onlineCount: 0, reportedCount: 0, items: [] } }),
  )
  await page.goto('/adapters')
  await expect(page.getByRole('alert')).toContainText('目录不可用')
  await page.getByRole('button', { name: '重试' }).click()
  await expect(page.getByText('尚未登记适配器')).toBeVisible()
  await expect(page.getByText(/--list-adapters/)).toBeVisible()
})

test('目录仅按完整的十进制页码翻页，非法后缀不能跳过首页', async ({ page }) => {
  const items = Array.from({ length: 21 }, (_, i) => ({
    ...article,
    code: 'article-' + i,
    name: '正文模板 ' + i,
  }))
  await page.route('**/api/crawler-adapters/catalog', (route) =>
    route.fulfill({ json: { onlineCount: 0, reportedCount: 0, items } }),
  )
  await page.goto('/adapters?page=2e2')
  await expect(page.getByRole('button', { name: '正文模板 0 article-0' })).toBeVisible()
  await expect(page.getByRole('button', { name: '正文模板 20 article-20' })).toHaveCount(0)
  await page.goto('/adapters?page=2')
  await expect(page.getByRole('button', { name: '正文模板 20 article-20' })).toBeVisible()
})
