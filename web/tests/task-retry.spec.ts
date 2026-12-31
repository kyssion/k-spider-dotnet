import { expect, test } from '@playwright/test'

/** 运行失败使用已保存的快照，推送失败覆盖无快照的旧任务。 */
function task(id: number, status: string) {
  return {
    id,
    status,
    nodeId: '11111111-1111-1111-1111-111111111111',
    taskType: 'channel_round',
    taskDetailJson: JSON.stringify({
      channel_id: 7,
      round_type: 'list',
      batch_limit: 10,
      execution:
        status === 'run_failed'
          ? {
              version: 1,
              source_adapter: 'stats.zxfb.list',
              detail_adapter: 'stats.zxfb.detail',
              write_mode: 'skip',
            }
          : undefined,
    }),
    extraJson: '{"fail_count":2,"last_error":"连接超时"}',
    createTime: '2026-11-10T11:00:00Z',
    updateTime: '2026-11-10T11:01:00Z',
  }
}

test('任务筛选回退和前进都不恢复旧行的重试确认', async ({ page }) => {
  const writes: string[] = []
  await page.route('**/api/tasks**', (route) => {
    const request = route.request()
    const url = new URL(request.url())
    if (request.method() !== 'GET') {
      writes.push(url.pathname)
      return route.fulfill({ status: 204 })
    }
    if (url.pathname === '/api/tasks/2') return route.fulfill({ json: task(2, 'run_failed') })
    const row = url.searchParams.has('status') ? task(2, 'run_failed') : task(1, 'running')
    return route.fulfill({ json: { items: [row], total: 1, page: 1, pageSize: 20 } })
  })
  await page.goto('/tasks')
  const status = page.getByRole('combobox', { name: '状态' })
  await status.selectOption('run_failed')
  const table = page.getByRole('table', { name: '任务列表' })
  await table.getByRole('button', { name: '重新执行' }).click()
  const dialog = page.getByRole('dialog')
  await expect(dialog.getByRole('button', { name: '确认重新执行' })).toBeVisible()
  await page.goBack()
  await expect(page).toHaveURL(/\/tasks$/)
  await expect(dialog).toHaveCount(0)
  await expect(table).toContainText('#1')
  await page.goForward()
  await expect(table).toContainText('#2')
  await expect(dialog).toHaveCount(0)
  expect(writes).toEqual([])
})

test('窄屏键盘操作从失败行跟踪移出筛选的任务，退出确认不提交', async ({ page }) => {
  await page.setViewportSize({ width: 360, height: 780 })
  const writes: string[] = []
  const reads: string[] = []
  await page.route('**/api/tasks**', (route) => {
    const request = route.request()
    const url = new URL(request.url())
    if (request.method() !== 'GET') {
      writes.push(request.method() + ' ' + url.pathname)
      return route.fulfill({ status: 204 })
    }
    if (url.pathname !== '/api/tasks') {
      reads.push(url.pathname)
      return route.fulfill({ json: task(7, 'success') })
    }
    // 重读后同一位置已经是另一条失败任务，跟踪入口只能按回执编号查详情。
    const row = task(writes.length ? 8 : 7, 'run_failed')
    return route.fulfill({ json: { items: [row], page: 1, pageSize: 20, total: 1 } })
  })
  await page.goto('/tasks?status=run_failed')
  const table = page.getByRole('table', { name: '任务列表' })
  const row = table.getByRole('row').filter({ hasText: '#7' })
  await expect(row).toContainText('channel_round')
  await expect(row.getByRole('cell', { name: '2', exact: true })).toBeVisible()
  await expect(row.getByText('11111111')).toHaveAttribute('title', task(7, 'run_failed').nodeId)
  const retry = row.getByRole('button', { name: '重新执行' })
  await row.getByRole('button', { name: '详情' }).focus()
  await page.keyboard.press('Tab')
  await expect(retry).toBeFocused()
  await page.keyboard.press('Enter')
  const dialog = page.getByRole('dialog', { name: '任务 #7' })
  const confirm = dialog.getByRole('button', { name: '确认重新执行' })
  await expect(confirm).toBeVisible()
  await page.keyboard.press('Escape')
  await expect(retry).toBeFocused()
  expect(writes).toEqual([])
  await page.keyboard.press('Space')
  await confirm.press('Enter')
  const notice = page.getByRole('status')
  await expect(notice).toContainText('任务 #7 已重新派发')
  await expect(table).toContainText('#8')
  await notice.getByRole('button', { name: '查看任务' }).press('Enter')
  await expect(dialog).toContainText('成功')
  await expect(dialog.getByRole('button', { name: /重新执行|确认取消/ })).toHaveCount(0)
  await expect(notice).toHaveCount(0)
  await page.keyboard.press('Escape')
  await expect(page).toHaveURL(/\/tasks\?status=run_failed$/)
  expect(reads).toEqual(['/api/tasks/7'])
  expect(writes).toEqual(['POST /api/tasks/7/retry'])
})

test('列表只为两种失败状态提供重试，确认期间不能重复提交', async ({ page }) => {
  const states = [
    'run_failed',
    'push_failed',
    'running',
    'pushed',
    'pushing',
    'cancelled',
    'success',
    'abandoned',
  ]
  let sends = 0
  let release!: () => void
  const gate = new Promise<void>((resolve) => {
    release = resolve
  })
  await page.route(/\/api\/tasks\?/, (route) =>
    route.fulfill({
      json: {
        items: states.map((status, i) => task(i + 1, status)),
        total: states.length,
        page: 1,
        pageSize: 20,
      },
    }),
  )
  await page.route('**/api/tasks/1/retry', async (route) => {
    sends++
    expect(route.request().method()).toBe('POST')
    expect(route.request().postData()).toBeNull()
    await gate
    states[0] = 'pushed'
    await route.fulfill({ status: 204 })
  })
  await page.goto('/tasks')
  const table = page.getByRole('table', { name: '任务列表' })
  const buttons = table.getByRole('button', { name: '重新执行' })
  await expect(buttons).toHaveCount(2)
  await table
    .getByRole('row')
    .filter({ hasText: '已放弃' })
    .getByRole('button', { name: '详情' })
    .click()
  const dialog = page.getByRole('dialog')
  await expect(dialog.getByRole('button', { name: /重新执行/ })).toHaveCount(0)
  await page.keyboard.press('Escape')
  await buttons.first().click()
  await expect(dialog).toContainText('原任务配置')
  await expect(dialog).toContainText('保留自动重试次数')
  await expect(dialog.getByText('失败原因', { exact: true })).toBeVisible()
  await expect(dialog.getByText('连接超时', { exact: true })).toBeVisible()
  expect(sends).toBe(0)
  const confirm = dialog.getByRole('button', { name: '确认重新执行' })
  await confirm.click()
  await expect(confirm).toBeDisabled()
  await page.keyboard.press('Escape')
  await expect(dialog).toBeVisible()
  release()
  await expect(dialog).toBeHidden()
  await expect(page.getByRole('status')).toContainText('任务 #1 已重新派发')
  await expect(buttons).toHaveCount(1)
  expect(sends).toBe(1)
})

test('详情重试提示下行失败，手动再试后保留筛选和页码，并可跟踪原任务', async ({ page }) => {
  await page.setViewportSize({ width: 390, height: 844 })
  let attempts = 0
  await page.route(/\/api\/tasks\?/, (route) =>
    route.fulfill({ json: { items: [task(33, 'push_failed')], page: 2, pageSize: 20, total: 21 } }),
  )
  await page.route('**/api/tasks/7', (route) =>
    route.fulfill({ json: task(7, attempts === 2 ? 'running' : 'push_failed') }),
  )
  await page.route('**/api/tasks/7/retry', (route) => {
    attempts++
    return attempts === 1
      ? route.fulfill({
          status: 503,
          json: { error: 'dispatch_failed', message: '推送失败，请检查节点连接后重试' },
        })
      : route.fulfill({ status: 204 })
  })
  await page.goto('/tasks?status=push_failed&page=2&task=7')
  const dialog = page.getByRole('dialog', { name: '任务 #7' })
  await dialog.getByRole('button', { name: '重新执行' }).click()
  await expect(dialog).toContainText('将读取渠道当前配置')
  const confirm = dialog.getByRole('button', { name: '确认重新执行' })
  await confirm.click()
  await expect(dialog.getByRole('alert')).toContainText('请检查节点连接')
  expect(attempts).toBe(1)
  await confirm.click()
  await expect(dialog).toBeHidden()
  await expect(page).toHaveURL(/\/tasks\?status=push_failed&page=2$/)
  await page.getByRole('button', { name: '查看任务' }).click()
  await expect(dialog).toContainText('运行中')
  await expect(dialog.getByRole('button', { name: /重新执行/ })).toHaveCount(0)
  expect(attempts).toBe(2)
})

test('取消失败后切换重试会清除旧错误，两个确认操作不能互相提交', async ({ page }) => {
  const writes: string[] = []
  await page.route(/\/api\/tasks\?/, (route) =>
    route.fulfill({ json: { items: [task(7, 'push_failed')], total: 1, page: 1, pageSize: 20 } }),
  )
  await page.route(/\/api\/tasks\/7\/(cancel|retry)/, (route) => {
    const url = new URL(route.request().url())
    writes.push(route.request().method() + ' ' + url.pathname)
    if (url.pathname.endsWith('/cancel')) {
      expect(url.searchParams.get('reason')).toBe('人工取消')
      return route.fulfill({ status: 409, json: { error: 'conflict', message: '取消未生效' } })
    }
    return route.fulfill({ status: 204 })
  })
  await page.goto('/tasks?task=7')
  const dialog = page.getByRole('dialog', { name: '任务 #7' })
  await dialog.getByRole('button', { name: '确认取消' }).click()
  await expect(dialog.getByRole('alert')).toHaveText('取消未生效')
  await dialog.getByRole('button', { name: '重新执行' }).click()
  await expect(dialog.getByRole('alert')).toHaveCount(0)
  await expect(dialog.getByRole('button', { name: '确认取消' })).toHaveCount(0)
  expect(writes).toEqual(['POST /api/tasks/7/cancel'])
  await dialog.getByRole('button', { name: '确认重新执行' }).click()
  await expect(page.getByRole('status')).toContainText('任务 #7 已重新派发')
  expect(writes).toEqual(['POST /api/tasks/7/cancel', 'POST /api/tasks/7/retry'])
})

for (const inList of [true, false]) {
  test(`重试冲突后仍然失败须重新确认，入口为${inList ? '列表' : '详情链接'}`, async ({ page }) => {
    const writes: string[] = []
    await page.route('**/api/tasks**', (route) => {
      const request = route.request()
      const path = new URL(request.url()).pathname
      if (request.method() !== 'GET') {
        writes.push(request.method() + ' ' + path)
        return route.fulfill(
          writes.length === 1 ? { status: 409, json: { error: 'conflict' } } : { status: 204 },
        )
      }
      // 同一编号、同一状态也可能已由另一代执行过，失败原因用于核对重读结果。
      const row = task(7, writes.length === 2 ? 'running' : 'run_failed')
      if (writes.length) row.extraJson = '{"fail_count":3,"last_error":"新一轮读取超时"}'
      if (path === '/api/tasks/7') return route.fulfill({ json: row })
      const items = inList ? [row] : []
      return route.fulfill({ json: { items, total: items.length, page: 1, pageSize: 20 } })
    })
    await page.goto(inList ? '/tasks' : '/tasks?task=7')
    const dialog = page.getByRole('dialog', { name: '任务 #7' })
    await page.getByRole('button', { name: '重新执行', exact: true }).click()
    const confirm = dialog.getByRole('button', { name: '确认重新执行' })
    await expect(dialog).toContainText('连接超时')
    await confirm.click()
    await expect(dialog.getByRole('alert')).toContainText('状态已变化')
    await expect(dialog).toContainText('新一轮读取超时')
    await expect(dialog.getByRole('button', { name: /确认重新执行|确认取消/ })).toHaveCount(0)
    await dialog.getByRole('button', { name: '重新执行', exact: true }).click()
    await expect(dialog.getByRole('alert')).toHaveCount(0)
    await expect(confirm).toBeEnabled()
    expect(writes).toEqual(['POST /api/tasks/7/retry'])
    await confirm.click()
    await expect(page.getByRole('status')).toContainText('任务 #7 已重新派发')
    expect(writes).toEqual(['POST /api/tasks/7/retry', 'POST /api/tasks/7/retry'])
  })
}

test('后台已接手时刷新抽屉，过期按钮和取消确认都不能误触', async ({ page }) => {
  let status = 'run_failed'
  await page.route(/\/api\/tasks\?/, (route) =>
    route.fulfill({ json: { items: [task(7, status)], total: 1, page: 1, pageSize: 20 } }),
  )
  await page.route('**/api/tasks/7/retry', (route) => {
    status = 'running'
    return route.fulfill({
      status: 409,
      json: { error: 'conflict', message: '任务或渠道状态已变化，请刷新后再试' },
    })
  })
  await page.goto('/tasks')
  await page.getByRole('button', { name: '重新执行' }).click()
  const dialog = page.getByRole('dialog', { name: '任务 #7' })
  await dialog.getByRole('button', { name: '确认重新执行' }).click()
  await expect(dialog.getByRole('alert')).toContainText('状态已变化')
  await expect(dialog).toContainText('运行中')
  await expect(dialog.getByRole('button', { name: /重新执行|确认取消/ })).toHaveCount(0)
})
