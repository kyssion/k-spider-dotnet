import { test, expect } from '@playwright/test'
import { TASKS } from './fixtures/management'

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
  const details = page.getByRole('button', { name: '详情' })
  await details.click()
  await expect(page.getByRole('dialog')).toContainText('channel_id')
  await page.keyboard.press('Escape')
  await expect(details).toBeFocused()
  expect(cancelled).toBe(false)
  await page.getByRole('button', { name: '取消' }).click()
  await expect(page.getByRole('dialog', { name: '任务 #1' })).toBeVisible()
  await page.getByRole('button', { name: '确认取消' }).click()
  await expect.poll(() => cancelled).toBe(true)
})

test('任务拒绝失真列表与错配详情，重读后只允许操作原编号', async ({ page }) => {
  const writes: string[] = []
  const upper = '9007199254740991'
  let valid = false
  // 保留网络上的十进制原文，两个不同的 bigint 在浏览器解码后会重合。
  const row = (id: string) => JSON.stringify(TASKS.items[0]).replace('"id":1', '"id":' + id)
  await page.route('**/api/tasks**', (route) => {
    const request = route.request()
    const path = new URL(request.url()).pathname
    if (request.method() !== 'GET') {
      writes.push(path)
      return route.fulfill({ status: 204 })
    }
    const body =
      path === '/api/tasks'
        ? valid
          ? '{"items":[],"total":0,"page":1,"pageSize":20}'
          : '{"items":[' +
            row('9007199254740992') +
            ',' +
            row('9007199254740993') +
            '],"total":2,"page":1,"pageSize":20}'
        : row(valid ? upper : '8')
    return route.fulfill({ contentType: 'application/json', body })
  })
  await page.goto('/tasks')
  await expect(page.getByRole('alert')).toContainText('响应异常')
  await expect(page.getByRole('button', { name: '取消' })).toHaveCount(0)
  await page.goto('/tasks?task=' + upper)
  const dialog = page.getByRole('dialog')
  await expect(dialog.getByRole('alert')).toContainText('任务详情加载失败')
  await expect(dialog.getByRole('button', { name: '确认取消' })).toHaveCount(0)
  expect(writes).toEqual([])
  valid = true
  await dialog.getByRole('button', { name: '重试' }).click()
  await dialog.getByRole('button', { name: '确认取消' }).click()
  await expect.poll(() => writes).toEqual(['/api/tasks/' + upper + '/cancel'])
})
