import { test, expect } from '@playwright/test'
import { metrics, updatedAt } from './fixtures/operations'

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
