import { expect, test } from '@playwright/test'
import { CATEGORIES, CHANNELS, TASKS } from './fixtures/management'

// 第二个窗口读取外部已提交的状态。第一个窗口仍有旧快照，收到冲突后只能重读，不能自动重发。
const conflict = { status: 409, json: { error: 'conflict' } }

for (const inList of [true, false]) {
  test(`取消冲突后核对已成功任务，入口为${inList ? '列表' : '详情链接'}`, async ({
    page,
    context,
  }) => {
    let completed = false
    const writes: string[] = []
    const reads: string[] = []
    await context.route('**/api/tasks**', (route) => {
      const request = route.request()
      const path = new URL(request.url()).pathname
      if (request.method() !== 'GET') {
        writes.push(request.method() + ' ' + path)
        return route.fulfill(conflict)
      }
      if (writes.length) reads.push(path)
      const task = { ...TASKS.items[0], status: completed ? 'success' : 'running' }
      if (path === '/api/tasks/1') return route.fulfill({ json: task })
      const items = inList ? [task] : []
      return route.fulfill({ json: { ...TASKS, items, total: items.length } })
    })
    await page.goto(inList ? '/tasks' : '/tasks?task=1')
    if (inList) await page.getByRole('button', { name: '取消' }).click()
    const dialog = page.getByRole('dialog', { name: '任务 #1' })
    await expect(dialog).toContainText('运行中')
    completed = true
    const other = await context.newPage()
    await other.goto('/tasks?task=1')
    await expect(other.getByRole('dialog')).toContainText('成功')
    await dialog.getByRole('button', { name: '确认取消' }).click()
    await expect(dialog).toContainText('成功')
    await expect(dialog.getByRole('alert')).toContainText('状态已变化')
    await expect(dialog.getByRole('button', { name: '确认取消' })).toHaveCount(0)
    expect(reads).toContain(inList ? '/api/tasks' : '/api/tasks/1')
    expect(writes).toEqual(['POST /api/tasks/1/cancel'])
  })
}

test('取消冲突时等待重读，仍在运行的新代次须重新打开确认', async ({ page }) => {
  let release!: () => void
  const gate = new Promise<void>((resolve) => {
    release = resolve
  })
  let writes = 0
  let reads = 0
  await page.route('**/api/tasks**', async (route) => {
    if (route.request().method() !== 'GET') {
      writes++
      return route.fulfill(conflict)
    }
    if (++reads === 2) await gate
    const row = { ...TASKS.items[0], extraJson: JSON.stringify({ fail_count: reads - 1 }) }
    return route.fulfill({ json: { ...TASKS, items: [row] } })
  })
  await page.goto('/tasks')
  const open = page.getByRole('button', { name: '取消', exact: true })
  await open.click()
  const dialog = page.getByRole('dialog')
  const confirm = dialog.getByRole('button', { name: '确认取消' })
  try {
    await confirm.click()
    await expect.poll(() => reads).toBe(2)
    await expect(confirm).toBeDisabled()
  } finally {
    release()
  }
  await expect(dialog.getByRole('alert')).toContainText('状态已变化')
  await expect(dialog).toContainText('"fail_count": 1')
  await expect(confirm).toHaveCount(0)
  await page.keyboard.press('Escape')
  await open.click()
  await expect(confirm).toBeEnabled()
  expect(writes).toBe(1)
})

test('取消冲突后列表和详情均读取失败，重试详情不会重发取消', async ({ page }) => {
  let writes = 0
  let details = 0
  await page.route('**/api/tasks**', (route) => {
    const request = route.request()
    if (request.method() !== 'GET') {
      writes++
      return route.fulfill(conflict)
    }
    if (!writes) return route.fulfill({ json: TASKS })
    if (new URL(request.url()).pathname === '/api/tasks/1' && ++details > 1)
      return route.fulfill({ json: { ...TASKS.items[0], status: 'success' } })
    return route.fulfill({ status: 404, json: { error: 'not_found' } })
  })
  await page.goto('/tasks?task=1')
  const dialog = page.getByRole('dialog')
  const confirm = dialog.getByRole('button', { name: '确认取消' })
  await confirm.click()
  await expect(dialog).toContainText('任务详情加载失败')
  await expect(confirm).toHaveCount(0)
  await dialog.getByRole('button', { name: '重试' }).click()
  await expect(dialog).toContainText('成功')
  await expect(confirm).toHaveCount(0)
  expect(writes).toBe(1)
})

for (const command of ['pause', 'resume']) {
  for (const path of ['/channels', '/channels/1']) {
    test(`渠道退役后${command} 冲突，${path} 不沿用旧确认`, async ({ page, context }) => {
      let status = command === 'pause' ? 'active' : 'paused'
      const writes: string[] = []
      await context.route('**/api/channel-categories', (route) =>
        route.fulfill({ json: CATEGORIES }),
      )
      await context.route('**/api/channels**', (route) => {
        const request = route.request()
        const url = new URL(request.url())
        if (request.method() !== 'GET') {
          writes.push(request.method() + ' ' + url.pathname)
          return route.fulfill(conflict)
        }
        const item = { ...CHANNELS.items[0], status }
        return route.fulfill({
          json: url.pathname === '/api/channels' ? { ...CHANNELS, items: [item] } : item,
        })
      })
      await page.goto(path)
      const pause = command === 'pause'
      const action = page.getByRole('button', { name: pause ? '暂停' : '恢复', exact: true })
      await expect(action).toBeVisible()
      if (pause) await action.click()
      status = 'retired'
      const other = await context.newPage()
      await other.goto('/channels/1')
      await expect(other.getByText('退役', { exact: true })).toBeVisible()
      await (pause ? page.getByRole('button', { name: '确认暂停' }) : action).click()
      await expect(page.getByRole('alert')).toContainText('状态已变化')
      if (pause) {
        const dialog = page.getByRole('dialog')
        await expect(dialog.getByRole('button', { name: '确认暂停' })).toHaveCount(0)
        await page.keyboard.press('Escape')
      }
      const view = path === '/channels' ? page.getByRole('table', { name: '渠道列表' }) : page
      await expect(view.getByText('退役', { exact: true })).toBeVisible()
      await expect(page.getByRole('button', { name: /^(暂停|恢复|立即采集)$/ })).toHaveCount(0)
      expect(writes).toEqual(['POST /api/channels/1/' + command])
    })
  }
}

test('暂停冲突后重读失败，只能重试查询', async ({ page }) => {
  let reads = 0
  let writes = 0
  await page.route('**/api/channels/**', (route) => {
    if (route.request().method() !== 'GET') {
      writes++
      return route.fulfill(conflict)
    }
    reads++
    if (reads === 2) return route.fulfill({ status: 404, json: { error: 'not_found' } })
    return route.fulfill({
      json: { ...CHANNELS.items[0], status: reads === 1 ? 'active' : 'retired' },
    })
  })
  await page.goto('/channels/1')
  await page.getByRole('button', { name: '暂停', exact: true }).click()
  await page.getByRole('button', { name: '确认暂停' }).click()
  await expect(page.getByRole('alert')).toContainText('加载失败')
  await expect(page.getByRole('button', { name: /暂停|恢复|立即采集/ })).toHaveCount(0)
  await page.getByRole('button', { name: '重试' }).click()
  await expect(page.getByText('退役', { exact: true })).toBeVisible()
  expect(reads).toBe(3)
  expect(writes).toBe(1)
})
