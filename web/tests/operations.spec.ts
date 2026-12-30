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
  inputState: 'current',
  updatedAt,
  sourceUrl: 'https://www.stats.gov.cn/',
}
const metrics = {
  onlineNodes: 1,
  pending: 2,
  failedArticles: 0,
  queuedJobs: 0,
  waitingArticles: 1,
  unsupportedDetails: 0,
  pausedJobs: 0,
  retryingJobs: 0,
  oldestQueuedAt: null,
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
      lastAttemptAt: updatedAt,
      lastSuccessfulRoundAt: updatedAt,
      stale: true,
      inactiveTaskId: 28,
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
      expect(route.request().postDataJSON()).toEqual({
        fromId: 12,
        toId: 12,
        requestId: expect.stringMatching(/^[0-9a-f-]{36}$/),
      })
      return route.fulfill({ status: 202, json: { id: 15 } })
    }
    return route.fulfill({ json: [] })
  })
  await page.route('**/api/article-jobs/history?**', (route) => {
    const match = new URL(route.request().url()).searchParams.get('id') === '15'
    const items =
      requests && match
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
              skipped: 0,
              updatedAt,
            },
          ]
        : []
    return route.fulfill({ json: { items, total: items.length, page: 1, pageSize: 10 } })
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
  await expect(page.getByLabel('作业编号')).toHaveValue('15')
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
  await page.route('**/api/article-jobs/history?**', (route) =>
    route.fulfill({ json: { items: [], page: 1, pageSize: 10, total: 0 } }),
  )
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

test('暂停作业按原编号确认恢复，保留筛选，支持区分空范围和跳过', async ({ page }) => {
  let resumed = 0
  await page.route('**/api/operations', (route) =>
    route.fulfill({ json: { ...metrics, pausedJobs: 1, oldestQueuedAt: updatedAt } }),
  )
  await page.route('**/api/article-jobs/history?**', (route) => {
    const search = new URL(route.request().url()).searchParams
    const job = {
      kind: 'replay',
      id: 19,
      fromId: 5,
      toId: 12,
      lastId: 8,
      status: 'paused',
      succeeded: 3,
      failed: 0,
      skipped: 1,
      storageFailures: 5,
      storageDetailId: 9,
      lastError: '重放存储失败',
      updatedAt,
    }
    const items =
      search.get('status') === 'paused' &&
      search.get('kind') === 'replay' &&
      search.get('id') === '19'
        ? resumed
          ? []
          : [job]
        : [
            { ...job, status: 'completed', id: 17, lastError: null },
            {
              ...job,
              status: 'completed',
              id: 18,
              succeeded: 0,
              skipped: 0,
              lastId: 0,
              lastError: null,
            },
          ]
    return route.fulfill({ json: { items, page: 1, pageSize: 10, total: items.length } })
  })
  await page.route('**/api/article-jobs/19/resume', (route) => {
    expect(route.request().method()).toBe('POST')
    resumed++
    return route.fulfill({ status: 204 })
  })
  await page.goto('/operations')
  await expect(page.getByRole('link', { name: '查看暂停作业' })).toHaveAttribute(
    'href',
    '/operations?kind=replay&status=paused',
  )
  await expect(page.getByText('区间无记录')).toBeVisible()
  await expect(page.getByText('完成含跳过')).toBeVisible()
  await page.getByLabel('作业编号').fill('19')
  await page.getByLabel('作业类型').selectOption('replay')
  await page.getByLabel('作业状态').selectOption('paused')
  await page.getByRole('button', { name: '筛选作业' }).click()
  await expect(page.getByText('重放存储失败 × 5')).toBeVisible()
  await expect(page.getByText('详情 #9', { exact: true })).toBeVisible()
  await expect(page.getByRole('link', { name: '无进展 #28' })).toHaveAttribute(
    'href',
    '/tasks?task=28',
  )
  await expect(page.getByText('已过期', { exact: true })).toBeVisible()
  await page.getByRole('button', { name: '恢复暂停作业' }).click()
  await expect(page.getByRole('dialog')).toContainText('从详情 #9 继续')
  expect(resumed).toBe(0)
  await page.getByRole('button', { name: '确认恢复' }).click()
  await expect(page.getByText('没有匹配的作业')).toBeVisible()
  await expect(page.getByLabel('作业编号')).toHaveValue('19')
  expect(resumed).toBe(1)
})

test('列表与抽屉明确区分原文待加工和不支持', async ({ page }) => {
  for (const [inputState, label] of [
    ['pending', '原文待加工'],
    ['unsupported', '当前原文暂不支持'],
  ]) {
    const row = { ...article, inputState }
    await page.route('**/api/articles?**', (route) =>
      route.fulfill({ json: { items: [row], total: 1, page: 1, pageSize: 20 } }),
    )
    await page.route('**/api/articles/4', (route) =>
      route.fulfill({ json: { ...row, body: '旧正文' } }),
    )
    await page.goto('/articles')
    await expect(page.getByText(label + ' · 历史结果')).toBeVisible()
    await page.getByRole('button', { name: article.title }).click()
    await expect(page.getByRole('dialog')).toContainText(label + ' · 历史结果')
    await expect(page.getByText('旧正文')).toBeVisible()
  }
})

test('查看轮次覆盖并确认恢复增量拒写', async ({ page }) => {
  let resumed = false
  await page.route('**/api/operations', (r) =>
    r.fulfill({
      json: {
        ...metrics,
        alerts: ['任务 #42 快照或派发信息异常，请核实后取消'],
        incrementalFaults: resumed ? 0 : 1,
        channels: [
          {
            ...metrics.channels[0],
            reportTaskId: 41,
            discovered: 16,
            uniqueLinks: 14,
            listed: 3,
            unlisted: 5,
            scanCapped: true,
            discoveryLimitStreak: 3,
            oldestPendingAt: updatedAt,
            added: 1,
            updated: 2,
            pendingDetails: 3,
            blockedDetails: 1,
          },
        ],
      },
    }),
  )
  await page.route('**/api/article-jobs/history?**', (r) =>
    r.fulfill({ json: { items: [], total: 0, page: 1, pageSize: 10 } }),
  )
  await page.route('**/api/article-faults?**', (r) =>
    r.fulfill({
      json: [
        {
          id: 8,
          channelId: 2,
          detailId: 12,
          attempts: 5,
          lastError: '增量存储失败',
          inputTime: updatedAt,
          nextAttemptAt: null,
        },
      ],
    }),
  )
  await page.route('**/api/article-faults/8/resume', (r) => {
    expect(r.request().method()).toBe('POST')
    resumed = true
    return r.fulfill({ status: 204 })
  })
  await page.goto('/operations')
  await expect(page.getByRole('link', { name: /任务 #42 快照/ })).toHaveAttribute(
    'href',
    '/tasks?task=42',
  )
  await expect(page.getByText('新增详情 1 · 覆盖 2')).toBeVisible()
  await expect(page.getByText('未保存 5')).toBeVisible()
  await expect(page.getByText('列表连续触顶 3 轮')).toBeVisible()
  await expect(page.getByText('已达扫描上限')).toBeVisible()
  await expect(page.getByText('最早待办')).toBeVisible()
  await expect(page.getByText('等待兼容节点 1')).toBeVisible()
  await page.getByRole('button', { name: '恢复增量 #8' }).click()
  expect(resumed).toBe(false)
  await page.getByRole('button', { name: '确认恢复增量' }).click()
  await expect(page.getByText('增量写入隔离')).toHaveCount(0)
  expect(resumed).toBe(true)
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

test('列表失败页与详情隔离分别展示，恢复时按隔离编号确认', async ({ page }) => {
  let resumed = false
  await page.route('**/api/operations', (r) =>
    r.fulfill({
      json: {
        ...metrics,
        detailFaults: resumed ? 0 : 1,
        channels: [
          {
            ...metrics.channels[0],
            reportTaskId: 44,
            completedPages: 1,
            failedPage: 2,
            listComplete: false,
            discovered: 50,
            uniqueLinks: 50,
            listed: 50,
            unlisted: 0,
            added: 1,
            updated: 0,
          },
        ],
      },
    }),
  )
  await page.route('**/api/article-jobs/history?**', (r) =>
    r.fulfill({ json: { items: [], total: 0, page: 1, pageSize: 10 } }),
  )
  await page.route('**/api/detail-faults?**', (r) =>
    r.fulfill({
      json: resumed
        ? []
        : [
            {
              id: 9,
              channelId: 2,
              sourceId: 23,
              attempts: 5,
              lastError: '详情存储失败',
              updatedAt,
              nextAttemptAt: null,
            },
          ],
    }),
  )
  await page.route('**/api/detail-faults/9/resume', (r) => {
    expect(r.request().method()).toBe('POST')
    resumed = true
    return r.fulfill({ status: 204 })
  })
  await page.goto('/operations')
  await expect(page.getByText('本次已完成 1 页', { exact: false })).toBeVisible()
  await expect(page.getByText('第 2 页失败')).toBeVisible()
  await expect(page.getByText('渠道 #2 · 资源 #23')).toBeVisible()
  await page.getByRole('button', { name: '恢复详情 #9' }).click()
  await expect(page.getByText(/后续采集轮次重新参与回填/)).toBeVisible()
  expect(resumed).toBe(false)
  await page.getByRole('button', { name: '确认恢复详情' }).click()
  await expect(page.getByText('详情写入隔离')).toHaveCount(0)
  expect(resumed).toBe(true)
})

test('区分最近尝试、历史报告与主机等待，冲突后重新核对许可', async ({ page }) => {
  const ids = ['32cac01c-daeb-43f9-9c89-549132099751', '69cf8115-f16c-4a08-9112-075370bc291d']
  const posted: string[] = []
  await page.route('**/api/article-jobs/history?**', (route) =>
    route.fulfill({ json: { items: [], total: 0, page: 1, pageSize: 10 } }),
  )
  await page.route('**/api/operations', (route) =>
    route.fulfill({
      json: {
        ...metrics,
        alerts: ['渠道 2 详情积压已达 24 小时'],
        incremental: {
          freshPending: 8,
          upgradePending: 17,
          retryPending: 2,
          oldestReadyAt: updatedAt,
          upgradeSince: updatedAt,
          lastSuccessAt: null,
        },
        oldestReadyReplay: { id: 52, lastId: 47, readySince: updatedAt, lastProgressAt: updatedAt },
        hostWaits: [
          { host: 'cool.example', cooldownUntil: updatedAt, reason: '来源响应 HTTP 429' },
          ...(posted.length < 2
            ? [{ host: 'review.example', leaseUntil: updatedAt, reviewId: ids[posted.length] }]
            : []),
        ],
        channels: [
          {
            ...metrics.channels[0],
            latestTaskId: 13,
            latestTaskStatus: 'run_failed',
            latestTaskError: '来源响应 HTTP 503',
            latestTaskAt: updatedAt,
            reportTaskId: 12,
            completedPages: 1,
            listComplete: true,
            discovered: 1,
            uniqueLinks: 1,
            listed: 1,
            added: 1,
            updated: 0,
            pendingDetails: 8,
            blockedDetails: 1,
            retryingDetails: 2,
            invalidRetryDetails: 1,
            invalidRetrySourceId: 16,
            invalidFailureCountDetails: 2,
            invalidFailureCountSourceId: 17,
            isolatedDetails: 3,
          },
        ],
      },
    }),
  )
  await page.route('**/api/host-reviews/*/resume', (route) => {
    const request = route.request()
    posted.push(request.method() + ' ' + new URL(request.url()).pathname)
    return posted.length === 1
      ? route.fulfill({ status: 409, json: { error: 'conflict', message: '许可已变化' } })
      : route.fulfill({ status: 204 })
  })
  await page.goto('/operations')
  for (const label of [
    '运行失败',
    '来源响应 HTTP 503',
    '列表完成',
    '内容退避 2',
    '重试时间异常 1 条 · 资源 #16',
    '失败计数异常 2 条 · 资源 #17',
    '可执行等待起点',
    '游标 #47',
    '最近推进',
    '换版待办',
    '新稿或变更',
    '到期重试',
    '换版积压起点',
    '最早可执行文章',
    '最近增量成功 —',
    '存储隔离 3',
    '等待兼容节点 1',
    '详情积压已达 24 小时',
    '冷却至',
  ]) {
    await expect(page.getByText(label)).toBeVisible()
  }
  for (const id of [12, 13]) {
    await expect(page.getByRole('link', { name: '任务 #' + id })).toHaveAttribute(
      'href',
      '/tasks?task=' + id,
    )
  }
  await page.getByRole('button', { name: '查看重放 #52' }).click()
  await expect(page.getByLabel('作业编号')).toHaveValue('52')
  const review = page.getByRole('button', { name: '核对主机' })
  const confirm = page.getByRole('button', { name: '已核对，确认解除' })
  await expect(review).toHaveCount(1)
  await review.click()
  await expect(page.getByRole('dialog')).toContainText('review.example')
  await page.keyboard.press('Escape')
  expect(posted).toEqual([])
  await review.click()
  await confirm.click()
  await expect(page.getByRole('alert')).toContainText('许可已变化')
  await expect(confirm).toBeDisabled()
  await page.keyboard.press('Escape')
  await review.click()
  await confirm.click()
  await expect(review).toHaveCount(0)
  await expect(page.getByText('cool.example')).toBeVisible()
  expect(posted).toEqual(ids.map((id) => 'POST /api/host-reviews/' + id + '/resume'))
})

test('重放丢失回执后沿用编号，成功后再提交使用新编号', async ({ page }) => {
  const keys: string[] = []
  await page.route('**/api/operations', (route) => route.fulfill({ json: metrics }))
  await page.route('**/api/article-jobs/history?**', (route) =>
    route.fulfill({ json: { items: [], total: 0, page: 1, pageSize: 10 } }),
  )
  await page.route('**/api/article-jobs', (route) => {
    keys.push(route.request().postDataJSON().requestId)
    if (keys.length === 1) return route.abort()
    return route.fulfill({ status: 202, json: { id: keys.length } })
  })
  await page.goto('/operations?detail=12')
  for (let i = 1; i <= 3; i++) {
    await page.getByLabel('起始详情编号').fill('12')
    await page.getByLabel('结束详情编号').fill('12')
    await page.getByRole('button', { name: '提交重放' }).click()
    await page.getByRole('button', { name: '确认重放' }).click()
    if (i === 1) {
      await expect(page.getByRole('dialog').getByRole('alert')).toBeVisible()
      await page.getByRole('button', { name: '取消' }).click()
    } else {
      await expect(page.getByLabel('作业编号')).toHaveValue(String(i))
    }
  }
  expect(keys).toHaveLength(3)
  expect(keys[0]).toBeTruthy()
  expect(keys[0]).toBe(keys[1])
  expect(keys[2]).not.toBe(keys[1])
})

test('重放收到不完整的成功回执，保留原编号直到人工核对成功', async ({ page }) => {
  const requests: string[] = []
  await page.route('**/api/operations', (route) => route.fulfill({ json: metrics }))
  await page.route('**/api/article-jobs/history?**', (route) =>
    route.fulfill({ json: { items: [], total: 0, page: 1, pageSize: 10 } }),
  )
  await page.route('**/api/article-jobs', (route) => {
    requests.push(route.request().postDataJSON().requestId)
    return route.fulfill({ status: 202, json: requests.length === 1 ? {} : { id: 42 } })
  })

  await page.goto('/operations?detail=12')
  await page.getByRole('button', { name: '提交重放' }).click()
  await page.getByRole('button', { name: '确认重放' }).click()
  await expect(page.getByRole('dialog').getByRole('alert')).toBeVisible()
  await expect(page.getByLabel('作业编号')).toHaveValue('')
  await page.reload()
  await page.getByRole('button', { name: '核对 #12 至 #12' }).click()
  expect(requests).toHaveLength(1)
  await page.getByRole('button', { name: '确认重放' }).click()
  await expect(page.getByLabel('作业编号')).toHaveValue('42')
  await expect(page.getByText('尚未收到回执')).toHaveCount(0)
  expect(requests[0]).toBeTruthy()
  expect(requests).toEqual([requests[0], requests[0]])
})

test('重放回执丢失后刷新与离开页面，按区间核对且不自动重发', async ({ page }) => {
  const keys: string[] = []
  await page.route('**/api/operations', (route) => route.fulfill({ json: metrics }))
  await page.route('**/api/article-jobs/history?**', (route) =>
    route.fulfill({ json: { items: [], total: 0, page: 1, pageSize: 10 } }),
  )
  await page.route('**/api/article-jobs', (route) => {
    const { fromId, toId, requestId } = route.request().postDataJSON()
    expect(fromId).toBe(12)
    expect(toId).toBe(keys.length === 1 ? 13 : 12)
    keys.push(requestId)
    if (keys.length < 3) return route.abort()
    return route.fulfill({ status: 202, json: { id: keys.length + 40 } })
  })
  await page.goto('/operations?detail=12')
  const confirm = async () => {
    await page.getByRole('button', { name: '提交重放' }).click()
    await page.getByRole('button', { name: '确认重放' }).click()
  }
  await confirm()
  await expect(page.getByRole('dialog').getByRole('alert')).toBeVisible()
  await page.reload()
  await page.getByLabel('结束详情编号').fill('13')
  expect(keys).toHaveLength(1)
  await confirm()
  await expect(page.getByRole('dialog').getByRole('alert')).toBeVisible()
  // 等待中转页真正读完列表，避免仅凭跳转速度取消请求而漏测离开面板。
  await page.route('**/api/tasks?**', (route) =>
    route.fulfill({ json: { items: [], total: 0, page: 1, pageSize: 20 } }),
  )
  await page.goto('/tasks')
  await expect(page.getByText('暂无任务', { exact: true })).toBeVisible()
  await page.goto('/operations?detail=12')
  await expect(page.getByLabel('结束详情编号')).toHaveValue('12')
  await expect(page.getByRole('button', { name: '核对 #12 至 #13' })).toBeVisible()
  expect(keys).toHaveLength(2)
  await confirm()
  await expect(page.getByLabel('作业编号')).toHaveValue('43')
  await expect(page.getByText('重放作业 #43 已核对，请查看当前进度')).toBeVisible()
  await expect(page.getByRole('button', { name: '核对 #12 至 #12' })).toHaveCount(0)
  await page.getByRole('button', { name: '核对 #12 至 #13' }).click()
  await expect(page.getByRole('dialog')).toContainText('原请求编号')
  await page.getByRole('button', { name: '取消' }).click()
  expect(keys[0]).toBeTruthy()
  expect(keys[1]).not.toBe(keys[0])
  expect(keys[2]).toBe(keys[0])
  await page.reload()
  await confirm()
  await expect(page.getByLabel('作业编号')).toHaveValue('44')
  expect(keys[3]).not.toBe(keys[0])
})

test('会话存储被禁用时保留当前面板重试能力并提示刷新风险', async ({ page }) => {
  await page.addInitScript(() => {
    Object.defineProperty(window, 'sessionStorage', {
      get() {
        throw new DOMException('拒绝存储', 'SecurityError')
      },
    })
  })
  const keys: string[] = []
  await page.route('**/api/operations', (route) => route.fulfill({ json: metrics }))
  await page.route('**/api/article-jobs/history?**', (route) =>
    route.fulfill({ json: { items: [], total: 0, page: 1, pageSize: 10 } }),
  )
  await page.route('**/api/article-jobs', (route) => {
    keys.push(route.request().postDataJSON().requestId)
    return route.abort()
  })
  await page.goto('/operations?detail=12')
  await expect(page.getByText(/会话存储不可用/)).toBeVisible()
  await page.getByRole('button', { name: '提交重放' }).click()
  for (let i = 0; i < 2; i++) {
    await page.getByRole('button', { name: '确认重放' }).click()
    await expect(page.getByRole('dialog').getByRole('alert')).toBeVisible()
    await page.getByRole('button', { name: '取消' }).click()
    if (i === 0) await page.getByRole('button', { name: '核对 #12 至 #12' }).click()
  }
  expect(keys).toHaveLength(2)
  expect(keys[0]).toBeTruthy()
  expect(keys[1]).toBe(keys[0])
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

test('按发布日期检索并跨页连续阅读，原文与筛选随当前稿件保持一致', async ({ page }) => {
  const publishedAt = '2026-09-07T11:44:01Z'
  const rows = [1, 2, 3].map((id) => ({
    ...article,
    id,
    title: '稿件' + id,
    detailId: id + 10,
    publishedAt: id === 1 ? null : publishedAt,
    matchContext: '前文 <script>吴清</script> 后文',
  }))
  let failed = false
  await page.route('**/api/articles?**', (route) => {
    const params = new URL(route.request().url()).searchParams
    const number = Number(params.get('page'))
    if (number === 2 && !failed) {
      failed = true
      return route.fulfill({ status: 503, json: { message: '不可用' } })
    }
    if (params.has('q')) {
      expect(params.get('publishedFrom')).toBe('2026-09-01')
      expect(params.get('publishedTo')).toBe('2026-09-30')
      expect(params.get('channelId')).toBe('2')
    }
    return route.fulfill({
      json: {
        items: number === 2 ? rows.slice(2) : rows.slice(0, 2),
        total: 3,
        page: number,
        pageSize: 2,
      },
    })
  })
  await page.route('**/api/articles/*', (route) => {
    const id = Number(route.request().url().split('/').at(-1))
    return route.fulfill({ json: { ...rows[id - 1], body: '当前正文' + id } })
  })
  await page.goto('/articles?channelId=2')
  await page.getByLabel('发布起日').fill('2026-09-01')
  await page.getByLabel('发布止日').fill('2026-09-30')
  await page.getByLabel('关键词').fill('吴清')
  await page.getByRole('button', { name: '搜索' }).click()
  const table = page.getByRole('table', { name: '文章结果' })
  await expect(table.locator('mark')).toHaveText(['吴清', '吴清'])
  await expect(table.locator('script')).toHaveCount(0)
  await table.getByRole('button', { name: '稿件1' }).click()
  const drawer = page.getByRole('dialog')
  const next = drawer.getByRole('button', { name: '下一篇' })
  const previous = drawer.getByRole('button', { name: '上一篇' })
  await expect(previous).toBeDisabled()
  await expect(drawer.getByText('发布时间 · 未知')).toBeVisible()
  await next.click()
  await expect(drawer.locator('article')).toHaveText('当前正文2')
  await next.click()
  await expect(drawer.getByRole('alert')).toContainText('翻页失败')
  await expect(drawer.locator('article')).toHaveText('当前正文2')
  await next.click()
  await expect(drawer.locator('article')).toHaveText('当前正文3')
  await expect(next).toBeDisabled()
  await expect(drawer.getByRole('button', { name: '核对原文 #13' })).toBeVisible()
  await expect(page).toHaveURL(/page=2/)
  await previous.click()
  await expect(drawer.locator('article')).toHaveText('当前正文2')
  await page.keyboard.press('Escape')
  await expect(page.getByLabel('发布起日')).toHaveValue('2026-09-01')
  await expect(page.getByLabel('关键词')).toHaveValue('吴清')
})

test('主机核对编号异常不能改为恢复同编号作业', async ({ page }) => {
  const writes: string[] = []
  await page.route('**/api/**', (route) => {
    const request = route.request()
    if (request.method() !== 'GET') {
      writes.push(request.url())
      return route.fulfill({ status: 204 })
    }
    return route.fulfill({
      json: request.url().endsWith('/api/operations')
        ? { ...metrics, hostWaits: [{ host: 'test.example', reviewId: 19 }] }
        : { items: [], total: 0, page: 1, pageSize: 10 },
    })
  })
  await page.goto('/operations')
  await page.getByRole('button', { name: '核对主机' }).click()
  await page.getByRole('button', { name: '已核对，确认解除' }).click()
  await expect(page.getByRole('dialog').getByRole('alert')).toBeVisible()
  expect(writes).toEqual([])
})
