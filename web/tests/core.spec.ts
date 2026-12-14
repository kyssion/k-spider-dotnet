import { test, expect } from '@playwright/test'

/** 总览 mock：覆盖 KPI、状态计数与最近失败。 */
const OVERVIEW = {
  generatedAt: '2026-11-10T12:00:00Z',
  channels: { total: 2, active: 1, paused: 1, retired: 0 },
  tasks: {
    total: 3,
    byStatus: {
      pushing: 0,
      push_failed: 1,
      pushed: 0,
      running: 1,
      run_failed: 0,
      success: 1,
      abandoned: 0,
      cancelled: 0,
    },
  },
  nodes: { total: 1, online: 1, offline: 0 },
  recentFailures: [
    {
      taskId: 7,
      channelId: 1,
      nodeId: '11111111-1111-1111-1111-111111111111',
      status: 'push_failed',
      failCount: 1,
      lastError: 'network down',
      updatedAt: '2026-11-10T11:59:00Z',
    },
  ],
}

/** 渠道列表 mock：包含一个 active 渠道供暂停操作。 */
const CHANNELS = {
  items: [
    {
      id: 1,
      categoryId: 2,
      channelName: '测试渠道',
      sourceAdapter: 'test.source',
      detailAdapter: 'test.detail',
      writeMode: 'overwrite',
      retentionDays: 30,
      status: 'active',
      scheduleJson: '{"enabled":true,"interval_seconds":60}',
      extraJson: '{}',
      createTime: '2026-11-01T00:00:00Z',
      updateTime: '2026-11-10T11:00:00Z',
    },
  ],
  page: 1,
  pageSize: 20,
  total: 1,
}

/** 分类树 mock：站点 → 模块两级。 */
const CATEGORIES = [
  { id: 1, parentId: null, name: '测试站点', path: 'test', sortNo: 0, status: 'active' },
  { id: 2, parentId: 1, name: '测试模块', path: 'test/module', sortNo: 0, status: 'active' },
]

/** 任务 mock：一个 running 任务用于取消确认。 */
const TASKS = {
  items: [
    {
      id: 1,
      nodeId: '11111111-1111-1111-1111-111111111111',
      taskType: 'channel_round',
      taskDetailJson: '{"channel_id":1}',
      status: 'running',
      extraJson: '{"fail_count":0}',
      createTime: '2026-11-10T11:00:00Z',
      updateTime: '2026-11-10T11:01:00Z',
    },
  ],
  page: 1,
  pageSize: 20,
  total: 1,
}

/** 注入渠道页所需的列表与分类 mock；返回记录到的渠道请求 URL。 */
async function mockChannelApis(page: import('@playwright/test').Page) {
  const channelRequests: string[] = []
  await page.route(/\/api\/channels(\?.*)?$/, (route) => {
    channelRequests.push(route.request().url())
    return route.fulfill({
      status: 200,
      contentType: 'application/json',
      body: JSON.stringify(CHANNELS),
    })
  })
  await page.route('**/api/channel-categories', (route) =>
    route.fulfill({
      status: 200,
      contentType: 'application/json',
      body: JSON.stringify(CATEGORIES),
    }),
  )
  return channelRequests
}

test('匿名用户可以直达总览', async ({ page }) => {
  await page.route('**/api/overview', (route) =>
    route.fulfill({
      status: 200,
      contentType: 'application/json',
      body: JSON.stringify(OVERVIEW),
    }),
  )

  await page.goto('/')

  await expect(page.getByRole('heading', { name: '总览' })).toBeVisible()
  await expect(page.getByText('非终态任务')).toBeVisible()
  await expect(page.getByText('最近失败任务')).toBeVisible()
})

test('渠道列表展示调度摘要且暂停需要二次确认', async ({ page }) => {
  await mockChannelApis(page)
  let paused = false
  await page.route(/\/api\/channels\/1\/pause$/, (route) => {
    paused = true
    return route.fulfill({ status: 204 })
  })

  await page.goto('/channels')

  await expect(page.getByRole('heading', { name: '渠道' })).toBeVisible()
  await expect(page.getByText('测试渠道')).toBeVisible()
  // schedule 摘要：60s → 每 1 分钟。
  await expect(page.getByText('每 1 分钟')).toBeVisible()

  await page.getByRole('button', { name: '暂停' }).click()
  // 确认前不得发起暂停请求。
  await expect(page.getByRole('dialog', { name: '暂停渠道「测试渠道」' })).toBeVisible()
  expect(paused).toBe(false)

  await page.getByRole('button', { name: '确认暂停' }).click()
  await expect.poll(() => paused).toBe(true)
})

test('渠道分类筛选写入 URL 并按分类请求', async ({ page }) => {
  const channelRequests = await mockChannelApis(page)

  await page.goto('/channels')
  await expect(page.getByRole('button', { name: '测试模块' })).toBeVisible()

  await page.getByRole('button', { name: '测试模块' }).click()

  await expect(page).toHaveURL(/category=2/)
  await expect.poll(() => channelRequests.some((url) => url.includes('categoryId=2'))).toBe(true)
})

test('取消任务需要二次确认', async ({ page }) => {
  let cancelled = false
  await page.route(/\/api\/tasks(\?.*)?$/, (route) =>
    route.fulfill({
      status: 200,
      contentType: 'application/json',
      body: JSON.stringify(TASKS),
    }),
  )
  await page.route(/\/api\/tasks\/1\/cancel(\?.*)?$/, (route) => {
    cancelled = true
    return route.fulfill({ status: 204 })
  })

  await page.goto('/tasks')

  await expect(page.getByRole('heading', { name: '任务' })).toBeVisible()
  await page.getByRole('button', { name: '取消' }).click()
  await expect(page.getByRole('dialog', { name: '任务 #1' })).toBeVisible()
  await page.getByRole('button', { name: '确认取消' }).click()
  await expect.poll(() => cancelled).toBe(true)
})

test('节点页展示节点状态', async ({ page }) => {
  await page.route('**/api/nodes', (route) =>
    route.fulfill({
      status: 200,
      contentType: 'application/json',
      body: JSON.stringify([
        {
          nodeId: '11111111-1111-1111-1111-111111111111',
          nodeType: 'crawler',
          status: 'online',
          deviceJson: '{"host":"node-1"}',
          extraJson: '{}',
          createTime: '2026-11-10T10:00:00Z',
          updateTime: '2026-11-10T11:00:00Z',
        },
      ]),
    }),
  )

  await page.goto('/nodes')

  await expect(page.getByRole('heading', { name: '节点' })).toBeVisible()
  await expect(page.getByText('在线', { exact: true })).toBeVisible()
})

test('渠道详情展示适配器与状态且暂停需要二次确认', async ({ page }) => {
  let paused = false
  await page.route('**/api/channels/1', (route) =>
    route.fulfill({
      status: 200,
      contentType: 'application/json',
      body: JSON.stringify(CHANNELS.items[0]),
    }),
  )
  await page.route(/\/api\/channels\/1\/pause$/, (route) => {
    paused = true
    return route.fulfill({ status: 204 })
  })

  await page.goto('/channels/1')

  await expect(page.getByRole('heading', { name: '测试渠道' })).toBeVisible()
  await expect(page.getByText('test.source')).toBeVisible()
  await expect(page.getByText('启用')).toBeVisible()

  await page.getByRole('button', { name: '暂停' }).click()
  await expect(page.getByRole('dialog', { name: '暂停渠道「测试渠道」' })).toBeVisible()
  expect(paused).toBe(false)
  await page.getByRole('button', { name: '确认暂停' }).click()
  await expect.poll(() => paused).toBe(true)
})
