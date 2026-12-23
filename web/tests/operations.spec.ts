import { test, expect } from '@playwright/test'

const updatedAt = '2026-12-23T09:00:00Z'
const article = {
  id: 4,
  channelId: 2,
  sourceId: 8,
  detailId: 12,
  channelName: '测试频道',
  title: '产业动态',
  status: 'success',
  updatedAt,
  sourceUrl: 'https://www.stats.gov.cn/',
}
const metrics = {
  onlineNodes: 1,
  pending: 2,
  failedArticles: 0,
  queuedJobs: 0,
  lastCycleAt: updatedAt,
  alerts: ['渠道 2 数据长时间未更新'],
  channels: [
    {
      channelId: 2,
      name: '测试频道',
      retentionDays: 30,
      expiredSources: 2,
      affectedDetails: 5,
      affectedArticles: 3,
      lastSourceAt: updatedAt,
    },
  ],
}

test('搜索文章并核对原文，重放须确认详情编号而非文章编号', async ({ page }) => {
  let requests = 0
  await page.route('**/api/articles?**', (route) => {
    const url = new URL(route.request().url())
    const matches =
      url.searchParams.get('q') === '产业' && url.searchParams.get('channelId') === '2'
    return route.fulfill({
      json: { items: matches ? [article] : [], total: matches ? 1 : 0, page: 1, pageSize: 20 },
    })
  })
  await page.route('**/api/articles/4', (route) =>
    route.fulfill({ json: { ...article, body: '正文 <script>标签</script>' } }),
  )
  await page.route('**/api/raw-data/details/12', (route) =>
    route.fulfill({
      json: {
        id: 12,
        sourceId: 8,
        recordKey: 'original',
        rawEncoding: 'base64',
        rawBase64: 'YWJj',
        rawSize: 3,
        fetchUrl: article.sourceUrl,
        adapter: 'web.html.detail',
        execStatus: 'success',
        dataStatus: 'normal',
        createTime: updatedAt,
        updateTime: updatedAt,
      },
    }),
  )
  await page.route('**/api/operations', (route) => route.fulfill({ json: metrics }))
  await page.route('**/api/article-jobs', (route) => {
    if (route.request().method() === 'POST') {
      requests++
      expect(route.request().postDataJSON()).toEqual({ fromId: 12, toId: 12 })
      return route.fulfill({ status: 202, json: { id: 15 } })
    }
    return route.fulfill({
      json: requests
        ? [
            {
              id: 15,
              kind: 'replay',
              status: 'queued',
              fromId: 12,
              toId: 12,
              succeeded: 0,
              failed: 0,
              lastId: 0,
              updatedAt,
            },
          ]
        : [],
    })
  })
  await page.goto('/articles')
  await page.getByLabel('关键词').fill('产业')
  await page.getByLabel('渠道编号').fill('2')
  await page.getByRole('button', { name: '搜索' }).click()
  await page.getByRole('button', { name: article.title }).click()
  await expect(page.getByText('正文 <script>标签</script>')).toBeVisible()
  await page.getByRole('button', { name: '核对原文 #12' }).click()
  await expect(page.getByText('original', { exact: true })).toBeVisible()
  await page.getByRole('link', { name: '重放此条' }).click()
  await expect(page.getByLabel('起始详情编号')).toHaveValue('12')
  await expect(page.getByText(metrics.alerts[0])).toBeVisible()
  await expect(page.getByRole('table', { name: '保留期预览' })).toContainText('30 天')
  await page.getByRole('button', { name: '提交重放' }).click()
  await page.getByRole('button', { name: '取消' }).click()
  expect(requests).toBe(0)
  await page.getByLabel('结束详情编号').fill('11')
  await page.getByRole('button', { name: '提交重放' }).click()
  await expect(page.getByRole('alert')).toContainText('结束编号不能小于')
  await page.getByLabel('结束详情编号').fill('12')
  await page.getByRole('button', { name: '提交重放' }).click()
  await page.getByRole('button', { name: '确认重放' }).click()
  await expect(page.getByText('重放作业 #15 已入队')).toBeVisible()
  await expect(page.getByText('等待处理')).toBeVisible()
  expect(requests).toBe(1)
})

test('渠道立即采集显示新建任务，窄屏运行页不横向溢出', async ({ page }) => {
  await page.route('**/api/channels/2', (route) =>
    route.fulfill({
      json: {
        id: 2,
        channelName: '测试频道',
        categoryId: 1,
        sourceAdapter: 'stats.zxfb.list',
        detailAdapter: 'stats.zxfb.detail',
        writeMode: 'skip',
        status: 'active',
        scheduleJson: '{}',
        extraJson: '{}',
        createTime: updatedAt,
        updateTime: updatedAt,
      },
    }),
  )
  await page.route('**/api/channels/2/run', (route) =>
    route.fulfill({ status: 202, json: { taskId: 5 } }),
  )
  await page.route('**/api/crawler-adapters/catalog', (route) =>
    route.fulfill({ json: { items: [], executionNodes: [], onlineCount: 0, reportedCount: 0 } }),
  )
  await page.goto('/channels/2')
  await page.getByRole('button', { name: '立即采集' }).click()
  await expect(page.getByRole('link', { name: '查看任务 #5' })).toHaveAttribute(
    'href',
    '/tasks?task=5',
  )
  await page.route('**/api/operations', (route) => route.fulfill({ json: metrics }))
  await page.route('**/api/article-jobs', (route) => route.fulfill({ json: [] }))
  await page.setViewportSize({ width: 375, height: 800 })
  await page.goto('/operations')
  await expect(page.getByText('相关详情', { exact: true }).first()).toBeAttached()
  expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(375)
})

test('文章筛选换行时保留可用输入宽度', async ({ page }) => {
  await page.route('**/api/articles?**', (route) =>
    route.fulfill({ json: { items: [article], total: 1, page: 1, pageSize: 20 } }),
  )
  await page.goto('/articles')
  await expect(page.getByRole('button', { name: article.title })).toBeVisible()
  for (const width of [375, 768, 1280]) {
    await page.setViewportSize({ width, height: 850 })
    const input = page.getByLabel('关键词')
    await expect(input).toBeVisible()
    expect(await input.evaluate((element) => element.clientWidth)).toBeGreaterThanOrEqual(180)
    expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(
      width,
    )
  }
})

test('监控查询失败时不显示正常，仍能翻看作业并单独重试', async ({ page }) => {
  let unavailable = true
  await page.route('**/api/operations', (route) =>
    unavailable
      ? route.fulfill({ status: 503, json: { error: 'storage', message: '监控暂不可用' } })
      : route.fulfill({ json: { ...metrics, alerts: [] } }),
  )
  await page.route('**/api/article-jobs', (route) =>
    route.fulfill({
      json: Array.from({ length: 11 }, (_, index) => ({
        id: 21 - index,
        kind: 'incremental',
        status: 'completed',
        lastId: 0,
        succeeded: 0,
        failed: 0,
        updatedAt,
      })),
    }),
  )
  await page.goto('/operations')
  await expect(page.getByRole('alert')).toContainText('加载失败')
  await expect(page.getByText('正常', { exact: true })).toHaveCount(0)
  await expect(page.getByRole('table', { name: '保留期预览' })).toHaveCount(0)
  await page.getByRole('button', { name: '下一页' }).click()
  await expect(page.getByRole('table', { name: '加工作业' })).toContainText('增量 #11')
  unavailable = false
  await page.getByRole('button', { name: '重试', exact: true }).click()
  await expect(page.getByText('正常', { exact: true })).toBeVisible()
  await expect(page.getByRole('table', { name: '保留期预览' })).toBeVisible()
})
