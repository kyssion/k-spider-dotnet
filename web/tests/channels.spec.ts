import { test, expect } from '@playwright/test'
import { CATEGORIES, CHANNELS, OVERVIEW } from './fixtures/management'

/** 注入渠道页所需的列表与分类 mock；返回记录到的渠道请求 URL。 */
async function mockChannelApis(page: import('@playwright/test').Page, channels = CHANNELS) {
  const channelRequests: string[] = []
  await page.route(/\/api\/channels(\?.*)?$/, (route) => {
    channelRequests.push(route.request().url())
    return route.fulfill({
      status: 200,
      contentType: 'application/json',
      body: JSON.stringify(channels),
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

test('窄屏导航可键盘关闭并跳转，宽表不撑开页面', async ({ page }) => {
  await page.setViewportSize({ width: 375, height: 720 })
  await page.route('**/api/overview', (route) => route.fulfill({ json: OVERVIEW }))
  await mockChannelApis(page)
  await page.goto('/')
  const menu = page.getByRole('button', { name: '打开导航' })
  const drawer = page.getByRole('dialog', { name: '控制台' })
  await menu.click()
  await expect(drawer).toBeVisible()
  await page.keyboard.press('Escape')
  await expect(menu).toBeFocused()
  await menu.click()
  await drawer.getByRole('link', { name: '渠道' }).click()
  await expect(drawer).toBeHidden()
  await expect(page.getByText('测试渠道')).toBeVisible()
  const category = page.getByRole('button', { name: /渠道分类/ })
  await category.click()
  await page.getByRole('button', { name: '测试模块' }).click()
  await expect(category).toHaveAttribute('aria-expanded', 'false')
  await expect(category).toHaveText(/测试模块/)
  await expect(category).toBeFocused()
  await expect(page).toHaveURL(/category=2/)
  await expect(page.getByRole('button', { name: '暂停' })).toBeInViewport({ ratio: 1 })
  expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBe(375)
})

test('渠道列表展示调度摘要且暂停需要二次确认', async ({ page }) => {
  const channel = { ...CHANNELS.items[0] }
  await mockChannelApis(page, { ...CHANNELS, items: [channel] })
  const writes: string[] = []
  await page.route(/\/api\/channels\/1\/pause$/, (route) => {
    writes.push(`${route.request().method()} pause`)
    channel.status = 'paused'
    return route.fulfill({ status: 204 })
  })
  await page.route(/\/api\/channels\/1\/resume$/, (route) => {
    writes.push(`${route.request().method()} resume`)
    channel.status = 'active'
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
  expect(writes).toEqual([])

  await page.getByRole('button', { name: '确认暂停' }).click()
  await expect.poll(() => writes).toEqual(['POST pause'])
  await expect(page.getByRole('dialog')).toBeHidden()
  await page.getByRole('button', { name: '恢复' }).click()
  await expect(page.getByRole('button', { name: '暂停' })).toBeEnabled()
  expect(writes).toEqual(['POST pause', 'POST resume'])
})

test('渠道分类筛选写入 URL 并按分类请求', async ({ page }) => {
  const channelRequests = await mockChannelApis(page)

  await page.goto('/channels')
  await expect(page.getByRole('button', { name: '测试模块' })).toBeVisible()

  await page.getByRole('button', { name: '测试模块' }).click()

  await expect(page).toHaveURL(/category=2/)
  await expect.poll(() => channelRequests.some((url) => url.includes('categoryId=2'))).toBe(true)
})

test('渠道翻页保留筛选，改分类重置页码，浏览器返回可恢复', async ({ page }) => {
  const requests = await mockChannelApis(page, { ...CHANNELS, total: 42 })
  await page.goto('/channels?status=active')
  await page.getByRole('button', { name: '下一页' }).click()
  await expect(page).toHaveURL(/status=active&page=2$/)
  await expect
    .poll(() =>
      requests.some((url) => {
        const query = new URL(url).searchParams
        return query.get('page') === '2' && query.get('status') === 'active'
      }),
    )
    .toBe(true)
  await page.getByRole('button', { name: '测试模块' }).click()
  await expect(page).toHaveURL(/status=active&category=2$/)
  await expect
    .poll(() =>
      requests.some((url) => {
        const query = new URL(url).searchParams
        return query.get('page') === '1' && query.get('categoryId') === '2'
      }),
    )
    .toBe(true)
  await page.goBack()
  await expect(page).toHaveURL(/status=active&page=2$/)
})

test('翻页占位行只读，切换分类后不能沿用旧渠道操作', async ({ page }) => {
  const writes: string[] = []
  let release!: () => void
  const nextPage = new Promise<void>((resolve) => {
    release = resolve
  })
  await page.route('**/api/channel-categories', (route) => route.fulfill({ json: CATEGORIES }))
  await page.route('**/api/channels**', async (route) => {
    const request = route.request()
    const { pathname, searchParams } = new URL(request.url())
    if (request.method() !== 'GET') {
      writes.push(pathname)
      return route.fulfill({ status: 204 })
    }
    const second = searchParams.get('page') === '2'
    if (second) await nextPage
    const id = searchParams.has('categoryId') ? 3 : second ? 2 : 1
    return route.fulfill({
      json: {
        ...CHANNELS,
        page: second ? 2 : 1,
        total: 22,
        items: [
          { ...CHANNELS.items[0], id, channelName: '列表渠道' + id },
          { ...CHANNELS.items[0], id: id + 10, status: 'paused', channelName: '暂停渠道' + id },
        ],
      },
    })
  })
  await page.goto('/channels')
  const rows = page.getByRole('table', { name: '渠道列表' })
  await page.getByRole('button', { name: '下一页' }).click()
  try {
    await expect(page).toHaveURL(/page=2/)
    await expect(rows).toContainText('列表渠道1')
    // 两种状态的所有写按钮都必须锁定，不能只防暂停。
    await expect(rows.getByRole('button', { disabled: true })).toHaveCount(6)
  } finally {
    release()
  }
  await expect(rows).toContainText('列表渠道2')
  await page.getByRole('button', { name: '测试模块' }).click()
  await expect(rows).toContainText('列表渠道3')
  await rows.getByRole('button', { name: '恢复' }).click()
  await expect.poll(() => writes).toEqual(['/api/channels/13/resume'])
})

test('键盘取消恢复行焦点，历史回退关闭上一范围的暂停与删除确认', async ({ page }) => {
  await mockChannelApis(page)
  const writes: string[] = []
  page.on('request', (request) => {
    if (request.method() !== 'GET') writes.push(request.url())
  })
  await page.goto('/channels')
  for (const name of ['暂停', '删除', '删除分类']) {
    await page.getByRole('button', { name: '测试模块' }).click()
    await expect(page).toHaveURL(/category=2/)
    await expect(page.getByRole('button', { name: '测试模块', pressed: true })).toBeVisible()
    const trigger = page.getByRole('button', { name, exact: true })
    await trigger.focus()
    await page.keyboard.press('Enter')
    await expect(page.getByRole('dialog')).toBeVisible()
    await page.keyboard.press('Escape')
    await expect(trigger).toBeFocused()
    await page.keyboard.press('Enter')
    await expect(page.getByRole('dialog')).toBeVisible()
    await page.goBack()
    await expect(page).toHaveURL(/\/channels$/)
    await expect(page.getByRole('dialog')).toHaveCount(0)
    await expect(page.getByRole('button', { name: '全部渠道', pressed: true })).toBeVisible()
  }
  expect(writes).toEqual([])
})
