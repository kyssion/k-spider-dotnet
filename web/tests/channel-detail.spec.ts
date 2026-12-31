import { test, expect } from '@playwright/test'
import { CHANNELS } from './fixtures/management'

test('地址中的渠道编号无法精确表示时不发详情请求', async ({ page }) => {
  const requested: string[] = []
  await page.route('**/api/channels/*', (route) => {
    requested.push(route.request().url())
    return route.fulfill({ json: CHANNELS.items[0] })
  })
  await page.goto('/channels/9007199254740993')
  await expect(page.getByText('渠道不存在')).toBeVisible()
  expect(requested).toEqual([])
})

test('渠道详情错配时不提供写入口，重读恢复后只对请求渠道建单', async ({ page }) => {
  const writes: string[] = []
  let reads = 0
  await page.route('**/api/channels/**', (route) => {
    const request = route.request()
    if (request.method() === 'GET') {
      return route.fulfill({
        json: { ...CHANNELS.items[0], id: ++reads === 1 ? 2 : 1 },
      })
    }
    writes.push(new URL(request.url()).pathname)
    return route.fulfill({ status: 202, json: { taskId: 9 } })
  })
  await page.goto('/channels/1')
  await expect(page.getByRole('alert')).toContainText('响应异常')
  await expect(page.getByRole('button', { name: /立即采集|暂停|恢复/ })).toHaveCount(0)
  expect(writes).toEqual([])
  await page.getByRole('button', { name: '重试' }).click()
  await page.getByRole('button', { name: '立即采集' }).click()
  await expect.poll(() => writes).toEqual(['/api/channels/1/run'])
})

test('渠道详情回退不能把上一渠道的暂停确认移给当前渠道', async ({ page }) => {
  const writes: string[] = []
  await page.route('**/api/channels/**', (route) => {
    const request = route.request()
    const path = new URL(request.url()).pathname
    if (request.method() !== 'GET') {
      writes.push(path)
      return route.fulfill({ status: 204 })
    }
    const id = Number(path.split('/').pop())
    return route.fulfill({ json: { ...CHANNELS.items[0], id, channelName: '渠道' + id } })
  })
  await page.goto('/channels/1')
  await expect(page.getByRole('heading', { name: '渠道1' })).toBeVisible()
  // 构造同一文档的相邻详情历史，不用整页重载掩盖路由复用时的状态残留。
  await page.evaluate(() => {
    history.pushState({ idx: history.state.idx + 1 }, '', '/channels/2')
    window.dispatchEvent(new PopStateEvent('popstate', { state: history.state }))
  })
  await expect(page.getByRole('heading', { name: '渠道2' })).toBeVisible()
  const pause = page.getByRole('button', { name: '暂停', exact: true })
  await pause.click()
  await expect(page.getByRole('dialog')).toContainText('渠道2')
  await page.goBack()
  await expect(page).toHaveURL(/\/channels\/1$/)
  await expect(page.getByRole('dialog')).toHaveCount(0)
  expect(writes).toEqual([])
  await pause.click()
  await expect(page.getByRole('dialog')).toContainText('渠道1')
  await page.getByRole('button', { name: '确认暂停' }).click()
  await expect.poll(() => writes).toEqual(['/api/channels/1/pause'])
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
  const nav = page.getByRole('navigation', { name: '主导航' })
  await expect(nav.locator('[aria-current="page"]')).toHaveText('渠道')
  await expect(page.getByRole('heading', { name: '测试渠道' })).toBeVisible()
  await expect(page.getByText('test.source')).toBeVisible()
  await expect(page.getByText('启用')).toBeVisible()

  await page.getByRole('button', { name: '暂停' }).click()
  await expect(page.getByRole('dialog', { name: '暂停渠道「测试渠道」' })).toBeVisible()
  expect(paused).toBe(false)
  await page.getByRole('button', { name: '确认暂停' }).click()
  await expect.poll(() => paused).toBe(true)
})
