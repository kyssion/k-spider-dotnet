import { test, expect } from '@playwright/test'
import { OVERVIEW, TASKS } from './fixtures/management'

test('匿名用户可以直达总览', async ({ page }) => {
  let reads = 0
  await page.route('**/api/overview', (route) => {
    reads++
    return route.fulfill({
      status: 200,
      contentType: 'application/json',
      body: JSON.stringify(OVERVIEW),
    })
  })

  await page.goto('/')

  await expect(page.getByRole('heading', { name: '总览' })).toBeVisible()
  await expect(page.getByText('非终态任务')).toBeVisible()
  await expect(page.getByRole('link', { name: /非终态任务/ })).toContainText(/非终态任务\s*2/)
  await expect(page.getByText('最近失败任务')).toBeVisible()
  await expect(page.getByText('更新于', { exact: false })).toContainText('20:00:00')
  await page.getByRole('combobox', { name: '展示时区' }).selectOption('UTC')
  await expect(page.getByText('更新于', { exact: false })).toContainText('12:00:00')
  expect(reads).toBe(1)
  const nodes = page.getByRole('region', { name: '节点概况' })
  await expect(nodes).toContainText(/在线节点\s*2\s*\/\s*3/)
  await expect(nodes).toContainText(/离线节点\s*1/)
  await expect(page.getByRole('link', { name: '查看节点' })).toHaveAttribute('href', '/nodes')
  await expect(page.getByRole('link', { name: '#7' })).toHaveAttribute(
    'href',
    '/tasks?status=push_failed&task=7',
  )
  await page.route(/\/api\/tasks\?/, (route) => route.fulfill({ json: TASKS }))
  await page.getByRole('link', { name: /^运行中\s*1$/ }).click()
  await expect(page).toHaveURL(/\/tasks\?status=running$/)
  await expect(page.getByRole('combobox', { name: '状态' })).toHaveValue('running')
})

test('总览失败任务进入详情，关闭后保留状态筛选', async ({ page }) => {
  let detailReads = 0
  await page.route('**/api/tasks/7', (route) => {
    detailReads++
    return route.fulfill({ status: 404, json: { error: 'not_found' } })
  })
  await page.route('**/api/overview', (route) => route.fulfill({ json: OVERVIEW }))
  await page.route(/\/api\/tasks\?.*status=push_failed/, (route) =>
    route.fulfill({
      json: {
        ...TASKS,
        items: [
          {
            ...TASKS.items[0],
            id: 7,
            status: 'push_failed',
            extraJson: '{"fail_count":1,"last_error":"network down"}',
          },
        ],
      },
    }),
  )
  await page.goto('/')
  await page.getByRole('link', { name: '#7' }).click()
  const task = page.getByRole('dialog', { name: '任务 #7' })
  await expect(task).toContainText('network down')
  expect(detailReads).toBe(0)
  await page.keyboard.press('Escape')
  await expect(task).toBeHidden()
  await expect(page).toHaveURL(/\/tasks\?status=push_failed$/)
  await expect(page.getByRole('combobox', { name: '状态' })).toHaveValue('push_failed')
  await page.goBack()
  await expect(page.getByRole('heading', { name: '总览' })).toBeVisible()
})

test('失败任务已移出当前页时按 ID 重试，终态不显示取消操作', async ({ page }) => {
  await page.route('**/api/overview', (route) => route.fulfill({ json: OVERVIEW }))
  await page.route(/\/api\/tasks\?.*status=push_failed/, (route) =>
    route.fulfill({
      json: { ...TASKS, items: [{ ...TASKS.items[0], id: 21, status: 'push_failed' }] },
    }),
  )
  // 任务可能在总览生成后已重试成功，详情以单条查询为准，不能套用列表首行的操作。
  let reads = 0
  await page.route('**/api/tasks/7', (route) => {
    reads++
    return reads === 1
      ? route.fulfill({ status: 404, json: { error: 'not_found' } })
      : route.fulfill({ json: { ...TASKS.items[0], id: 7, status: 'success' } })
  })
  await page.goto('/')
  await page.getByRole('link', { name: '#7' }).click()
  const task = page.getByRole('dialog', { name: '任务 #7' })
  await expect(task.getByRole('alert')).toContainText('任务不存在')
  await expect(task.getByRole('button', { name: '确认取消' })).toHaveCount(0)
  await task.getByRole('button', { name: '重试' }).click()
  await expect(task.getByText('成功', { exact: true })).toBeVisible()
  await expect(task.getByRole('button', { name: '确认取消' })).toHaveCount(0)
  expect(reads).toBe(2)
  await page.keyboard.press('Escape')
  await expect(page).toHaveURL(/\/tasks\?status=push_failed$/)
  await expect(page.getByText('#21', { exact: true })).toBeVisible()
})

test('刷新失败保留上次快照并提示数据未更新', async ({ page }) => {
  await page.route('**/api/overview', (route) => route.fulfill({ json: OVERVIEW }))
  await page.goto('/')
  const failures = page.getByRole('table', { name: '最近失败任务' })
  await expect(failures).toContainText('network down')
  await page.route('**/api/overview', (route) =>
    route.fulfill({ status: 404, json: { error: 'not_found', message: '读取失败' } }),
  )
  await page.getByRole('button', { name: '刷新' }).click()
  await expect(page.getByRole('alert')).toContainText('当前显示上次快照')
  await expect(failures).toContainText('network down')
  await expect(page.getByRole('link', { name: /任务总数/ })).toContainText(/任务总数\s*3/)
})

test('总览请求失败保留错误，重试成功才显示空快照', async ({ page }) => {
  // 等浏览器呈现加载态后才放行首次响应，避免依赖网络时延。
  let release!: () => void
  const pending = new Promise<void>((resolve) => {
    release = resolve
  })
  let recover = false
  await page.route('**/api/overview', async (route) => {
    await pending
    return recover
      ? route.fulfill({
          json: {
            ...OVERVIEW,
            channels: { total: 0, active: 0, paused: 0, retired: 0 },
            tasks: { total: 0, byStatus: {} },
            nodes: { total: 0, online: 0, offline: 0 },
            recentFailures: [],
          },
        })
      : route.fulfill({ status: 404, json: { error: 'not_found', message: '总览暂不可用' } })
  })
  await page.goto('/')
  await expect(page.getByRole('status')).toContainText('正在加载总览')
  await expect(page.getByRole('button', { name: '刷新' })).toBeDisabled()
  release()
  await expect(page.getByText('总览暂不可用')).toBeVisible()
  const channelTotal = page.getByRole('link', { name: /渠道总数/ })
  await expect(channelTotal).toContainText(/渠道总数\s*—\s*启用/)
  await expect(page.getByText('暂无失败任务')).toHaveCount(0)
  recover = true
  await page.getByRole('button', { name: '重试' }).click()
  await expect(page.getByText('暂无失败任务')).toBeVisible()
  await expect(channelTotal).toContainText(/渠道总数\s*0\s*启用/)
  await expect(page.getByRole('alert')).toHaveCount(0)
})
