import { expect, test, type Page, type Request } from '@playwright/test'

const node = '11111111-1111-1111-1111-111111111111'
const second = '22222222-2222-2222-2222-222222222222'
const time = '2026-12-25T02:00:00Z'
const conflict = '渠道 12 在途任务冲突 #19、#85，请核对后取消多余任务'
const metrics = {
  onlineNodes: 1,
  pending: 1,
  failedArticles: 0,
  queuedJobs: 1,
  waitingArticles: 0,
  unsupportedDetails: 0,
  pausedJobs: 0,
  retryingJobs: 0,
  oldestQueuedAt: null,
  lastCycleAt: time,
  alerts: [conflict, '日志 渠道 12 任务 #99'],
  channels: Array.from({ length: 12 }, (_, i) => ({
    channelId: i + 1,
    name: '财经 ' + (i + 1),
    retentionDays: 30,
    expiredSources: i,
    affectedDetails: 0,
    affectedArticles: 0,
    pendingDetails: 1,
    repeatedFailure: i === 11,
    invalidRetryDetails: i === 11 ? 1 : 0,
    invalidRetrySourceId: i === 11 ? 101 : null,
  })),
}

/** 作业查询须与渠道诊断筛选隔离，地址栏携带的详情号不能自行提交重放。 */
async function mockJobs(page: Page) {
  await page.route('**/api/article-jobs/history?**', (r) => {
    const params = new URL(r.request().url()).searchParams
    expect(
      [...params.keys()].every((k) => ['id', 'page', 'pageSize', 'kind', 'status'].includes(k)),
    ).toBe(true)
    return r.fulfill({ json: { items: [], total: 0, page: 1, pageSize: 10 } })
  })
}

test('调度等待按渠道定位，建单后刷新解除且不再列入待核对', async ({ page }) => {
  await mockJobs(page)
  const message = '渠道 1 定时任务到期未建单，匹配节点已满载'
  const wait = { key: 'schedule:1', code: 'schedule', severity: 'warning', channelId: 1, message }
  let assigned = false
  await page.route('**/api/operations', (r) =>
    r.fulfill({
      json: {
        ...metrics,
        channels: [metrics.channels[0]],
        alerts: assigned ? [] : [message],
        alertItems: assigned ? [] : [wait],
      },
    }),
  )
  await page.goto('/operations?scope=attention')
  const area = page.getByRole('region', { name: '渠道诊断' })
  const link = page.getByRole('link', { name: message })
  await expect(area.getByRole('link', { name: '财经 1 #1' })).toBeVisible()
  await link.click()
  await expect(area.getByLabel('渠道名称或 #编号')).toHaveValue('#1')
  assigned = true
  await page.goto('/operations?scope=attention')
  await expect(area).toBeVisible()
  await expect(link).toHaveCount(0)
  await expect(area.getByRole('link', { name: '财经 1 #1' })).toHaveCount(0)
})

test('告警逐一定位冲突、按编号查资源，作业和渠道分页互不覆盖', async ({ page }) => {
  await mockJobs(page)
  await page.route('**/api/operations', (r) => r.fulfill({ json: metrics }))
  await page.goto('/operations?detail=18&id=52')
  const area = page.getByRole('region', { name: '渠道诊断' })
  await expect(page.getByRole('link', { name: '核对任务 #19' })).toHaveAttribute(
    'href',
    '/tasks?task=19',
  )
  await expect(page.getByRole('link', { name: '核对任务 #85' })).toHaveAttribute(
    'href',
    '/tasks?task=85',
  )
  await expect(page.getByRole('link', { name: /日志 渠道/ })).toHaveCount(0)
  await area.getByLabel('排查范围').selectOption('pending')
  await area.getByText('筛选渠道').click()
  await area.getByRole('button', { name: '下一页' }).click()
  await expect(area.getByText('第 2 / 2 页，共 12 条')).toBeVisible()
  await expect(page.getByLabel('作业编号')).toHaveValue('52')
  await page.getByLabel('作业编号').fill('23')
  await page.getByText('筛选作业').click()
  await expect(page).toHaveURL(/channelPage=2/)
  await page.getByRole('link', { name: conflict }).click()
  await expect(area).toBeFocused()
  await expect(area.getByLabel('渠道名称或 #编号')).toHaveValue('#12')
  await expect(area.getByLabel('排查范围')).toHaveValue('')
  await expect(area.getByText('连续采集失败')).toBeVisible()
  await expect(area.getByRole('link', { name: /重试时间异常/ })).toHaveAttribute(
    'href',
    '/raw-data/sources/101?channelId=12',
  )
  await page.reload()
  await expect(area).toBeFocused()
  await expect(page.getByLabel('作业编号')).toHaveValue('23')
  await expect(page.getByLabel('起始详情编号')).toHaveValue('18')
  await page.goBack()
  await expect(area.getByText('第 2 / 2 页，共 12 条')).toBeVisible()
  await page.setViewportSize({ width: 375, height: 800 })
  await expect(area.getByRole('link', { name: '财经 12 #12' })).toBeVisible()
  expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(375)
})

test('节点镜像与连接能力分开，任务按节点和状态服务端查询，切换时移除旧行', async ({ page }) => {
  await page.route('**/api/nodes', (r) =>
    r.fulfill({
      json: [{ nodeId: second, status: 'offline', nodeType: 'crawler', updateTime: time }],
    }),
  )
  await page.route('**/api/crawler-adapters/catalog', (r) =>
    r.fulfill({
      json: {
        onlineCount: 2,
        reportedCount: 1,
        executionNodes: [{ nodeId: node, executionVersion: 1, allowedHosts: ['feed.example.org'] }],
        items: [
          { code: 'web.json.list', supportingNodeIds: [node] },
          { code: 'other.detail', supportingNodeIds: [] },
        ],
      },
    }),
  )
  let release!: () => void
  const waiting = new Promise<void>((resolve) => {
    release = resolve
  })
  const seen: URLSearchParams[] = []
  await page.route('**/api/tasks?**', async (r) => {
    const p = new URL(r.request().url()).searchParams
    seen.push(p)
    const id = p.get('nodeId')
    if (id === second) await waiting
    const task = {
      id: id === second ? 28 : p.get('page') === '2' ? 18 : 38,
      taskType: 'channel_round',
      status: 'run_failed',
      nodeId: id,
      taskDetailJson: JSON.stringify({
        channel_id: 12,
        round_type: 'list',
        execution: {
          version: 1,
          source_adapter: 'web.json.list',
          detail_adapter: 'web.html.detail',
          write_mode: 'skip',
          crawl: { list_url: 'https://old.example.org/list' },
        },
      }),
      extraJson: '{}',
      createTime: time,
      updateTime: time,
    }
    await r.fulfill({
      json: { page: Number(p.get('page')), pageSize: 20, total: 21, items: [task] },
    })
  })
  await mockJobs(page)
  let reads = 0
  await page.route('**/api/operations', (r) => {
    expect(r.request().method()).toBe('GET')
    reads++
    return r.fulfill({
      json: {
        ...metrics,
        hostWaits: [
          { host: 'feed.example.org', reason: '另一主机', cooldownUntil: time },
          { host: 'old.example.org', reason: '来源限流', cooldownUntil: time },
        ],
      },
    })
  })
  await page.goto('/nodes')
  const live = page.getByRole('table', { name: '采集连接能力' })
  await expect(live).toContainText('feed.example.org')
  await expect(live).not.toContainText('other.detail')
  await expect(page.getByText(/未上报 1/)).toBeVisible()
  await expect(page.getByRole('table', { name: '节点列表' })).toContainText('离线')
  await page.setViewportSize({ width: 375, height: 812 })
  expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(375)
  await live.getByText('查看任务').click()
  await expect(page.getByLabel('节点编号')).toHaveValue(node)
  await page.getByLabel('状态', { exact: true }).selectOption('run_failed')
  await page.getByRole('button', { name: '下一页' }).click()
  const table = page.getByRole('table', { name: '任务列表' })
  await expect(page.getByText('第 2 / 2 页，共 21 条')).toBeVisible()
  await expect(table).toContainText('#18')
  expect(Object.fromEntries(seen.at(-1)!)).toEqual({
    nodeId: node,
    status: 'run_failed',
    page: '2',
    pageSize: '20',
  })
  await page.getByLabel('节点编号').fill(second)
  await page.getByText('筛选节点').click()
  try {
    await expect.poll(() => seen.at(-1)?.get('nodeId')).toBe(second)
    expect(seen.at(-1)?.get('page')).toBe('1')
    expect(seen.at(-1)?.get('status')).toBe('run_failed')
    await expect(page.getByRole('button', { name: '重新执行' })).toHaveCount(0)
  } finally {
    release()
  }
  await expect(table).toContainText('#28')
  await table.getByText('详情', { exact: true }).click()
  const drawer = page.getByRole('dialog')
  await expect(drawer.getByText(/快照列表主机/)).toContainText('old.example.org')
  expect(reads).toBe(0)
  // 已加载的任务页只需读取快照，核对主机不应提前下载其他页面的脚本。
  const scripts: string[] = []
  const trackScript = (request: Request) => {
    if (request.resourceType() === 'script') scripts.push(request.url())
  }
  page.on('request', trackScript)
  await drawer.getByRole('button', { name: '核对主机等待' }).click()
  await expect(drawer.getByRole('status')).toContainText('来源限流')
  page.off('request', trackScript)
  expect(scripts).toEqual([])
  await expect(drawer).not.toContainText('另一主机')
  expect(reads).toBe(1)
  await page.getByRole('link', { name: '渠道 #12 运行诊断' }).click()
  await expect(page.getByLabel('渠道名称或 #编号')).toHaveValue('#12')
  await page.goBack()
  await expect(page.getByLabel('节点编号')).toHaveValue(second)
  await page.getByLabel('节点编号').fill('bad-id')
  await page.getByText('筛选节点').click()
  await expect(page.getByText(/节点编号无效/)).toBeVisible()
  await expect(table).toHaveCount(0)
  expect(seen.every((p) => [node, second].includes(p.get('nodeId')!))).toBe(true)
})

test('手动刷新重读当前隔离记录，旧目录缺少明细时保留镜像与明确提示', async ({ page }) => {
  await mockJobs(page)
  await page.route('**/api/operations', (r) => r.fulfill({ json: { ...metrics, detailFaults: 1 } }))
  let serial = 0
  await page.route('**/api/detail-faults?**', (r) =>
    r.fulfill({
      json: [
        {
          id: ++serial,
          channelId: 12,
          sourceId: 18,
          attempts: 1,
          lastError: '隔离版本 ' + serial,
          updatedAt: time,
        },
      ],
    }),
  )
  await page.goto('/operations')
  await expect(page.getByText(/隔离版本 1/)).toBeVisible()
  await page.getByRole('button', { name: '刷新' }).click()
  await expect(page.getByText(/隔离版本 2/)).toBeVisible()
  await expect(page.getByRole('button', { name: '恢复详情 #1' })).toHaveCount(0)
  await page.route('**/api/nodes', (r) => r.fulfill({ json: [] }))
  await page.route('**/api/crawler-adapters/catalog', (r) =>
    r.fulfill({ json: { onlineCount: 1, reportedCount: 1, items: [] } }),
  )
  await page.goto('/nodes')
  await expect(page.getByText('当前目录缺少执行能力明细')).toBeVisible()
  await expect(page.getByText('暂无节点')).toBeVisible()
  await expect(page.getByText('暂无在线采集节点')).toHaveCount(0)
  await page.route('**/api/crawler-adapters/catalog', (r) =>
    r.fulfill({ json: { onlineCount: 0, reportedCount: 0, items: [] } }),
  )
  await page.getByRole('button', { name: '刷新' }).click()
  await expect(page.getByText('暂无在线采集节点')).toBeVisible()
  await page.route('**/api/crawler-adapters/catalog', (r) =>
    r.fulfill({ status: 400, json: { code: 'invalid', message: '目录读取失败' } }),
  )
  await page.getByRole('button', { name: '刷新' }).click()
  await expect(page.getByRole('alert')).toContainText('加载失败')
  await expect(page.getByText('暂无在线采集节点')).toHaveCount(0)
  await expect(page.getByText('暂无节点')).toBeVisible()
})

test('文案改变仍可定位告警对象，历史趋势按需加载且可在窄屏逐时核对', async ({ page }) => {
  await page.setViewportSize({ width: 375, height: 812 })
  await mockJobs(page)
  const alertItems = [
    {
      key: 'conflict:12',
      code: 'conflict',
      channelId: 12,
      taskIds: [19, 85],
      severity: 'critical',
      message: '任务归属冲突',
    },
    {
      key: 'retry:12',
      code: 'retry',
      channelId: 12,
      sourceId: 101,
      severity: 'warning',
      message: '时间异常',
    },
    { key: 'stalled:13', code: 'stalled', jobId: 13, severity: 'warning', message: '重放停滞' },
  ]
  await page.route('**/api/operations', (r) =>
    r.fulfill({ json: { ...metrics, alerts: alertItems.map((a) => a.message), alertItems } }),
  )
  const hits: string[] = []
  await page.route('**/api/operations/trends?**', (r) => {
    const period = new URL(r.request().url()).searchParams.get('window')!
    hits.push(period)
    const daily = period === '24h'
    return r.fulfill({
      json: Array.from({ length: daily ? 288 : 168 }, (_, i) => {
        const bucket = new Date(Date.parse(time) + i * (daily ? 5 : 60) * 60000).toISOString()
        return {
          bucket,
          sampledAt: i === 0 ? null : bucket,
          alerts: i === 0 ? null : i % 6,
          pending: i === 0 ? null : i % 27,
        }
      }),
    })
  })
  await page.goto('/operations?channel=Feed')
  await expect(page.getByRole('link', { name: '任务归属冲突' })).toHaveAttribute(
    'href',
    /channel=%2312#diagnostics/,
  )
  await expect(page.getByRole('link', { name: '核对任务 #85' })).toHaveAttribute(
    'href',
    '/tasks?task=85',
  )
  await page.getByLabel('告警级别').selectOption('warning')
  await expect(page.getByText('任务归属冲突')).toHaveCount(0)
  await expect(page.getByRole('link', { name: '资源 #101', exact: true })).toHaveAttribute(
    'href',
    '/raw-data/sources/101?channelId=12',
  )
  expect(hits).toEqual([])
  await page.getByText('历史趋势').click()
  await expect(page.getByText(/有效读数 287/)).toBeVisible()
  await page.getByLabel('趋势指标').selectOption('pending')
  await expect(page.getByText(/样本峰值 26/)).toBeVisible()
  await page.getByLabel('趋势窗口').selectOption('7d')
  await expect(page.getByText(/有效读数 167/)).toBeVisible()
  await page.getByRole('slider').press('Home')
  await expect(page.getByRole('slider')).toHaveAttribute('aria-valuetext', /缺测/)
  expect(hits).toEqual(['24h', '7d'])
  expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(375)
  await page.getByRole('link', { name: '重放停滞' }).click()
  await expect(page.getByLabel('作业编号')).toHaveValue('13')
  await expect(page.locator('#jobs')).toBeFocused()
})

test('同一节点镜像离线但连接在线，窄屏仍按连接上报展示负载和能力', async ({ page }) => {
  await page.setViewportSize({ width: 360, height: 800 })
  await page.route('**/api/nodes', (r) =>
    r.fulfill({
      json: [{ nodeId: node, status: 'offline', nodeType: 'crawler', updateTime: time }],
    }),
  )
  await page.route('**/api/crawler-adapters/catalog', (r) =>
    r.fulfill({
      json: {
        onlineCount: 1,
        reportedCount: 1,
        executionNodes: [{ nodeId: node, executionVersion: 1, allowedHosts: [] }],
        nodeLoads: [{ nodeId: node, runningTasks: 0, maxInFlight: 4, lastSeen: time }],
        items: [{ code: 'web.json.list', supportingNodeIds: [node] }],
      },
    }),
  )
  await page.goto('/nodes')
  const live = page.getByRole('table', { name: '采集连接能力' })
  const mirror = page.getByRole('table', { name: '节点列表' })
  await expect(mirror).toContainText('离线')
  await expect(live).toContainText('v1')
  await expect(live.getByText('无', { exact: true })).toBeVisible()
  await expect(live.getByLabel('心跳在跑数')).toHaveAttribute('aria-valuetext', '0 / 4')
  await expect(live.getByRole('link', { name: 'web.json.list' })).toHaveAttribute(
    'href',
    '/adapters?code=web.json.list',
  )
  for (const area of [live, mirror]) {
    await expect(area.getByRole('link', { name: '查看任务' })).toHaveAttribute(
      'href',
      '/tasks?nodeId=' + node,
    )
  }
  expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(360)

  // 刷新时目录可能未带适配器集合。连接仍要显示，旧编码不能继续用于跳转。
  await page.route('**/api/crawler-adapters/catalog', (r) =>
    r.fulfill({
      json: {
        onlineCount: 1,
        reportedCount: 1,
        executionNodes: [{ nodeId: node, executionVersion: 2, allowedHosts: [] }],
      },
    }),
  )
  await page.getByRole('button', { name: '刷新' }).click()
  await expect(live).toContainText('v2')
  await expect(live).toContainText('未提供')
  await expect(live.getByRole('link', { name: 'web.json.list' })).toHaveCount(0)
})

test('实时负载覆盖未上报能力的连接，刷新不保留已离线连接', async ({ page }) => {
  await page.route('**/api/nodes', (r) => r.fulfill({ json: [] }))
  let full = true
  await page.route('**/api/crawler-adapters/catalog', (r) =>
    r.fulfill({
      json: {
        onlineCount: full ? 2 : 1,
        reportedCount: 1,
        items: [],
        executionNodes: [{ nodeId: node, executionVersion: 1, allowedHosts: [] }],
        nodeLoads: [
          { nodeId: node, runningTasks: 0, maxInFlight: 4, lastSeen: time },
          ...(full ? [{ nodeId: second, runningTasks: 6, maxInFlight: 4, lastSeen: time }] : []),
        ],
      },
    }),
  )
  await page.goto('/nodes')
  const live = page.getByRole('table', { name: '采集连接能力' })
  const row = live.getByRole('row').filter({ hasText: second })
  await expect(row).toContainText('6 / 4')
  await expect(row).toContainText('已达上限')
  await expect(row).toContainText('未上报')
  await expect(row.locator('time')).toHaveAttribute('datetime', time)
  await expect(row.getByRole('link', { name: '查看任务' })).toHaveAttribute(
    'href',
    '/tasks?nodeId=' + second,
  )
  await page.setViewportSize({ width: 375, height: 812 })
  await expect(page.getByText(/在跑合计 6/)).toBeVisible()
  expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(375)
  full = false
  await page.getByRole('button', { name: '刷新' }).click()
  await expect(row).toHaveCount(0)
  await expect(page.getByText(/在跑合计 0/)).toBeVisible()
})
