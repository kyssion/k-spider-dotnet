import { test, expect } from '@playwright/test'
import { article, metrics, updatedAt } from './fixtures/operations'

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
  await page.route('**/api/article-jobs/history?**', (route) =>
    route.fulfill({ json: { items: [], page: 1, pageSize: 10, total: 0 } }),
  )
  await page.setViewportSize({ width: 375, height: 800 })
  await page.goto('/operations')
  await expect(page.getByText('相关详情', { exact: true }).first()).toBeAttached()
  expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(375)
})

test('监控查询失败时不显示正常，仍能翻看作业并单独重试', async ({ page }) => {
  let unavailable = true
  await page.route('**/api/operations', (route) =>
    unavailable
      ? route.fulfill({ status: 503, json: { error: 'storage', message: '监控暂不可用' } })
      : route.fulfill({ json: { ...metrics, alerts: [] } }),
  )
  await page.route('**/api/article-jobs/history?**', (route) => {
    const search = new URL(route.request().url()).searchParams
    const page = Number(search.get('page'))
    expect(search.get('pageSize')).toBe('10')
    const items = Array.from({ length: 11 }, (_, index) => ({
      id: 21 - index,
      kind: 'incremental',
      status: 'completed',
      lastId: 0,
      succeeded: 0,
      failed: 0,
      updatedAt,
    })).slice((page - 1) * 10, page * 10)
    return route.fulfill({ json: { items, total: 11, page, pageSize: 10 } })
  })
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

test('手动刷新只重读当前作业筛选，同时更新监控并保留预填和渠道条件', async ({ page }) => {
  const refreshed: string[] = []
  let refreshing = false
  await page.route('**/api/operations', (route) =>
    route.fulfill({ json: refreshing ? { ...metrics, alerts: ['监控已更新'] } : metrics }),
  )
  await page.route('**/api/article-jobs/history?**', (route) => {
    const kind = new URL(route.request().url()).searchParams.get('kind') ?? ''
    if (refreshing) refreshed.push(kind)
    const id = refreshing ? 23 : kind ? 22 : 21
    const items = [
      {
        id,
        kind: 'replay',
        fromId: 1,
        toId: 3,
        status: 'completed',
        succeeded: 3,
        failed: 0,
        skipped: 0,
        lastId: 3,
        updatedAt,
      },
    ]
    return route.fulfill({ json: { items, page: 1, pageSize: 10, total: 1 } })
  })
  await page.goto('/operations?detail=12&channel=测试')
  await expect(page.getByText(/重放 #21 ·/)).toBeVisible()
  await page.getByLabel('作业类型').selectOption('replay')
  await page.getByRole('button', { name: '筛选作业' }).click()
  await expect(page.getByText(/重放 #22 ·/)).toBeVisible()
  refreshing = true
  await page.getByRole('button', { name: '刷新', exact: true }).click()
  await expect(page.getByText('监控已更新')).toBeVisible()
  await expect(page.getByText(/重放 #23 ·/)).toBeVisible()
  expect(refreshed).toEqual(['replay'])
  const params = new URL(page.url()).searchParams
  expect(params.get('detail')).toBe('12')
  expect(params.get('channel')).toBe('测试')
})

test('区分列表结束、扫描上限、确定失败与待核对的写入', async ({ page }) => {
  const reasons = ['completed', 'scan_limit', 'read_error', 'parse_error', 'write_error', 'unknown']
  await page.route('**/api/operations', (r) =>
    r.fulfill({
      json: {
        ...metrics,
        channels: reasons.map((listStopReason, i) => ({
          ...metrics.channels[0],
          channelId: i + 1,
          reportTaskId: i + 1,
          completedPages: 1,
          failedPage: listStopReason.endsWith('_error') ? 2 : null,
          listStopReason,
          listComplete: i < 2,
        })),
      },
    }),
  )
  await page.route('**/api/article-jobs/history?**', (r) =>
    r.fulfill({ json: { items: [], total: 0, page: 1, pageSize: 20 } }),
  )
  await page.goto('/operations')
  for (const label of [
    '列表完成',
    '扫描触顶',
    '第 2 页读取失败',
    '第 2 页解析失败',
    '第 2 页写入已回滚',
    '写入结果待核对',
  ]) {
    await expect(page.getByText(label)).toBeVisible()
  }
  await expect(page.getByText('第 2 页失败')).toHaveCount(0)
})

test('文章质量按需查询，缺测与零值分开，重试后能定位到未读稿件', async ({ page }) => {
  let queries = 0
  const empty = {
    channelId: 1,
    name: '空渠道',
    sources: 0,
    sourceFailures: 0,
    details: 0,
    readable: 0,
    failed: 0,
    waiting: 0,
    unsupported: 0,
    readableRate: null,
    lagP95Ms: null,
    sampleSourceId: null,
    sampleDetailId: null,
  }
  await page.route('**/api/operations', (route) => route.fulfill({ json: metrics }))
  await page.route('**/api/article-jobs/history?**', (route) =>
    route.fulfill({ json: { items: [], total: 0, page: 1, pageSize: 20 } }),
  )
  // 第一次响应由用例放行，确保确实展示了独立的加载态。
  let release!: () => void
  const pending = new Promise<void>((resolve) => {
    release = resolve
  })
  await page.route('**/api/operations/article-quality', async (route) => {
    expect(route.request().method()).toBe('GET')
    queries++
    if (queries === 1) {
      await pending
      return route.fulfill({ status: 503, json: { message: '暂不可用' } })
    }
    return route.fulfill({
      json: [
        empty,
        {
          ...empty,
          channelId: 2,
          name: '待查',
          sources: 4,
          sourceFailures: 1,
          details: 3,
          failed: 1,
          waiting: 1,
          unsupported: 1,
          readableRate: 0,
          sampleSourceId: 8,
          sampleDetailId: 12,
        },
        {
          ...empty,
          channelId: 3,
          name: '有正文',
          sources: 2,
          details: 2,
          readable: 2,
          readableRate: 1,
          lagP95Ms: queries === 2 ? 0 : 1200,
        },
      ],
    })
  })
  await page.route('**/api/raw-data/details/12', (route) =>
    route.fulfill({
      json: {
        id: 12,
        sourceId: 8,
        recordKey: '原稿编号',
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
  await page.goto('/operations')
  await expect(page.getByRole('region', { name: '运行指标' })).toBeVisible()
  expect(queries).toBe(0)
  await page.getByText('分渠道文章质量', { exact: true }).click()
  await expect(page.getByText('正在统计文章质量…')).toBeVisible()
  release()
  const table = page.getByRole('table', { name: '分渠道文章质量' })
  await expect(page.getByText('文章质量查询失败')).toBeVisible()
  await expect(table).toHaveCount(0)
  await page.getByRole('button', { name: '重试' }).click()
  await expect(table.getByRole('row').filter({ hasText: '空渠道' }).getByText('缺测')).toHaveCount(
    2,
  )
  await expect(table.getByRole('row').filter({ hasText: '待查' }).getByRole('cell')).toHaveText(
    ['待查 #2', '4', '1', '3', '0', '0%', '1', '1', '1', '缺测', '核对详情 #12'],
    { useInnerText: true },
  )
  await expect(table.getByText('0 ms')).toBeVisible()
  await page.getByRole('button', { name: '刷新文章质量' }).click()
  await expect(table.getByText('1200 ms')).toBeVisible()
  await page.setViewportSize({ width: 390, height: 844 })
  await table.getByRole('button', { name: '核对详情 #12' }).click()
  const dialog = page.getByRole('dialog')
  await expect(dialog.getByText('原稿编号')).toBeVisible()
  await expect(dialog.getByRole('link', { name: '查看资源 #8' })).toHaveAttribute(
    'href',
    '/raw-data/sources/8',
  )
  expect(queries).toBe(3)
})
