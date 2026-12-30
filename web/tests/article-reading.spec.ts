import { test, expect } from '@playwright/test'
import { article } from './fixtures/operations'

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
