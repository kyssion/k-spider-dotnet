import { expect, test } from '@playwright/test'

test('文章筛选传递原始渠道编号，保留超出 JS 安全范围的合法长整数', async ({ page }) => {
  const channels: (string | null)[] = []
  const pages: (string | null)[] = []
  await page.route('**/api/articles?**', (route) => {
    const params = new URL(route.request().url()).searchParams
    channels.push(params.get('channelId'))
    pages.push(params.get('page'))
    return route.fulfill({ json: { items: [], total: 0, page: 1, pageSize: 20 } })
  })
  const channel = '9007199254740993'
  await page.goto('/articles?page=2e2&channelId=' + channel)
  await expect(page.getByText('没有匹配的文章')).toBeVisible()
  expect(channels).toEqual([channel])
  expect(pages).toEqual(['1'])
  await expect(page.getByLabel('渠道编号')).toHaveValue(channel)
  await page.getByLabel('关键词').fill('样文')
  await page.getByRole('button', { name: '搜索' }).click()
  await expect.poll(() => channels.length).toBe(2)
  expect(channels).toEqual([channel, channel])
  await page.getByRole('button', { name: '重置' }).click()
  await expect.poll(() => channels.length).toBe(3)
  expect(channels[2]).toBeNull()
})

test('重放区间拒绝会舍入成整数的小数及指数写法，纠正后只提交指定区间', async ({ page }) => {
  const writes: unknown[] = []
  await page.route('**/api/operations', (route) => route.fulfill({ status: 503, json: {} }))
  await page.route('**/api/article-jobs/history?**', (route) =>
    route.fulfill({ json: { items: [], total: 0, page: 1, pageSize: 10 } }),
  )
  await page.route('**/api/article-jobs', (route) => {
    writes.push(route.request().postDataJSON())
    return route.fulfill({ status: 202, json: { id: 9 } })
  })
  await page.goto('/operations?detail=12')
  const start = page.getByLabel('起始详情编号')
  const end = page.getByLabel('结束详情编号')
  const submit = page.getByRole('button', { name: '提交重放' })
  // 这些字符串先经 Number 转换会变成合法整数，不能据此打开写操作确认框。
  for (const [from, to] of [
    ['11.99999999999999999', '12'],
    ['12', '2e2'],
    ['12', '9007199254740993'],
  ]) {
    await start.fill(from)
    await end.fill(to)
    await submit.click()
    await expect(page.getByRole('dialog')).toHaveCount(0)
    await expect(page.getByText(/请填写有效的详情编号/)).toBeVisible()
  }
  expect(writes).toEqual([])
  await start.fill('12')
  await end.fill('13')
  await submit.click()
  await page.getByRole('button', { name: '确认重放' }).click()
  await expect(page.getByText('重放作业 #9 已入队')).toBeVisible()
  expect(writes).toEqual([expect.objectContaining({ fromId: 12, toId: 13 })])
})
