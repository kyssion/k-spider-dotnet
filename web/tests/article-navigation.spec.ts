import { expect, test, type Page, type Route } from '@playwright/test'
import { article } from './fixtures/operations'

/** 先建立一条空列表历史，再进入有结果的筛选。相邻两篇分别使用不同的原文和重放编号。 */
async function openResult(page: Page, secondPage: (route: Route) => void) {
  await page.route('**/api/articles?**', (route) => {
    const params = new URL(route.request().url()).searchParams
    if (params.get('page') === '2') return secondPage(route)
    const items = params.get('q') === '产业' ? [article] : []
    return route.fulfill({ json: { items, page: 1, pageSize: 1, total: items.length * 2 } })
  })
  await page.route('**/api/articles/*', (route) => {
    const id = Number(route.request().url().split('/').at(-1))
    return route.fulfill({ json: { ...article, id, detailId: id + 8, body: '正文' + id } })
  })
  await page.goto('/articles')
  await expect(page.getByText('没有匹配的文章')).toBeVisible()
  await page.getByLabel('关键词').fill('产业')
  await page.getByRole('button', { name: '搜索' }).click()
  await page.getByRole('button', { name: article.title }).click()
  await expect(page.getByRole('dialog').locator('article')).toHaveText('正文4')
}

const second = { items: [{ ...article, id: 5, detailId: 13 }], page: 2, pageSize: 1, total: 2 }

test('回退到空列表关闭文章与重放入口，前进不复活旧抽屉', async ({ page }) => {
  await openResult(page, (route) => route.abort())
  await page.goBack()
  await expect(page.getByText('没有匹配的文章')).toBeVisible()
  await expect(page.getByRole('dialog')).toHaveCount(0)
  await expect(page.getByText('重放此条')).toHaveCount(0)
  await page.goForward()
  await expect(page.getByRole('button', { name: article.title })).toBeVisible()
  await expect(page.getByRole('dialog')).toHaveCount(0)
})

for (const scenario of ['回退再前进后成功', '回退再前进后失败', '关闭后成功']) {
  test('跨页响应在' + scenario + '，不得接管重新打开的正文', async ({ page }) => {
    let hold!: (route: Route) => void
    const pending = new Promise<Route>((resolve) => (hold = resolve))
    await openResult(page, hold)
    const next = page.getByRole('button', { name: '下一篇' })
    await next.click()
    const request = await pending
    if (scenario.startsWith('关闭')) {
      await page.keyboard.press('Escape')
    } else {
      await page.goBack()
      await expect(page.getByText('没有匹配的文章')).toBeVisible()
      await page.goForward()
    }
    await page.getByRole('button', { name: article.title }).click()
    await expect(next).toBeEnabled()
    const current = page.url()
    const finished = page.waitForEvent('requestfinished', (r) => r === request.request())
    await request.fulfill(
      scenario.endsWith('失败') ? { status: 503, json: { error: 'old_error' } } : { json: second },
    )
    await finished
    // 等待浏览器绘制迟到响应可能触发的路由和状态变更。
    await page.evaluate(
      () =>
        new Promise<void>((done) =>
          requestAnimationFrame(() => requestAnimationFrame(() => done())),
        ),
    )
    await expect(page).toHaveURL(current)
    const dialog = page.getByRole('dialog')
    await expect(dialog.locator('article')).toHaveText('正文4')
    await expect(dialog.getByRole('alert')).toHaveCount(0)
    await expect(dialog.getByText('重放此条')).toHaveAttribute('href', '/operations?detail=12')
  })
}

test('错页响应不替换正文或污染缓存，重新请求正确页后才更新原文和重放编号', async ({ page }) => {
  let attempts = 0
  await openResult(page, (route) =>
    route.fulfill({ json: ++attempts === 1 ? { ...second, page: 1 } : second }),
  )
  const current = page.url()
  const dialog = page.getByRole('dialog')
  const next = dialog.getByRole('button', { name: '下一篇' })
  await next.click()
  await expect(dialog.getByRole('alert')).toBeVisible()
  await expect(dialog.locator('article')).toHaveText('正文4')
  await expect(page).toHaveURL(current)
  await next.click()
  await expect(dialog.locator('article')).toHaveText('正文5')
  await expect(page).toHaveURL(/page=2/)
  expect(new URL(page.url()).searchParams.get('q')).toBe('产业')
  await expect(dialog.getByRole('button', { name: '核对原文 #13' })).toBeVisible()
  await expect(dialog.getByText('重放此条')).toHaveAttribute('href', '/operations?detail=13')
  await page.goBack()
  await expect(page.getByText('没有匹配的文章')).toBeVisible()
  await expect(dialog).toHaveCount(0)
})
