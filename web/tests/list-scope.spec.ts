import { expect, test, type Page } from '@playwright/test'
import { CATEGORIES, CHANNELS } from './fixtures/management'

/** 记录真实的筛选参数。意外放宽范围时返回一条可暂停的渠道，不能只断言页面为空。 */
async function trackLists(page: Page) {
  const queries: URL[] = []
  await page.route('**/api/channel-categories', (route) => route.fulfill({ json: CATEGORIES }))
  await page.route(/\/api\/(channels|raw-data\/sources)\?/, (route) => {
    const url = new URL(route.request().url())
    queries.push(url)
    return route.fulfill({
      json: url.pathname.endsWith('/channels')
        ? CHANNELS
        : { items: [], total: 0, page: 1, pageSize: 20 },
    })
  })
  return queries
}

for (const address of [
  '/channels?category=abc',
  '/channels?category=0',
  '/channels?category=1&category=2',
  '/raw-data?categoryId=9223372036854775808',
  '/raw-data?channelId=',
  '/raw-data?channelId=2e3',
  '/raw-data?hasDetail=maybe',
  '/raw-data?hasDetail=false&hasDetail=true',
]) {
  test('非法条件不发列表请求，重置后回退也不沿用已缓存的结果 ' + address, async ({ page }) => {
    const queries = await trackLists(page)
    await page.goto(address)
    const error = page.getByRole('alert')
    await expect(error).toContainText('筛选条件无效')
    expect(queries).toHaveLength(0)
    await page.getByRole('link', { name: '重置筛选' }).click()
    const visible = address.startsWith('/channels')
      ? page.getByRole('button', { name: '暂停', exact: true })
      : page.getByText('暂无资源')
    await expect(visible).toBeVisible()
    const first = queries.length
    await page.goBack()
    await expect(error).toContainText('筛选条件无效')
    await expect(visible).toHaveCount(0)
    expect(queries).toHaveLength(first)
    await page.goForward()
    await expect(visible).toBeVisible()
    const count = queries.length
    await page.goBack()
    await expect(error).toBeVisible()
    await expect(visible).toHaveCount(0)
    expect(queries).toHaveLength(count)
  })
}

test('分类与渠道长整数原样过滤，普通页码仍回退，否定条件在提交后保留', async ({ page }) => {
  const category = '9007199254740993'
  const channel = '9223372036854775807'
  const queries = await trackLists(page)
  await page.goto('/channels?category=' + category + '&page=1e2')
  await expect(page.getByRole('button', { name: '暂停', exact: true })).toBeVisible()
  expect(queries[0].searchParams.get('categoryId')).toBe(category)
  expect(queries[0].searchParams.get('page')).toBe('1')

  await page.goto('/raw-data?categoryId=' + category + '&channelId=' + channel + '&hasDetail=false')
  await expect(page.getByText('暂无资源')).toBeVisible()
  await expect(page.getByLabel('指定渠道')).toHaveValue(channel)
  await expect(page.getByLabel('关联详情')).toHaveValue('false')
  await page.getByLabel('执行状态').selectOption('success')
  const filtered = page.waitForResponse('**/api/raw-data/sources?*execStatus=success*')
  await page.getByRole('button', { name: '筛选', exact: true }).click()
  await filtered
  await expect(page.getByText('暂无资源')).toBeVisible()
  const resources = queries.filter((url) => url.pathname.endsWith('/sources'))
  expect(resources.map((url) => url.searchParams.get('execStatus'))).toEqual([null, 'success'])
  for (const { searchParams } of resources) {
    expect(searchParams.get('channelId')).toBe(channel)
    expect(searchParams.get('hasDetail')).toBe('false')
  }
  // 包括资源页的渠道下拉列表，不能展示全部分类的渠道。
  expect(queries.filter((url) => url.pathname.endsWith('/channels'))).toHaveLength(2)
  for (const url of queries) expect(url.searchParams.get('categoryId')).toBe(category)
})
