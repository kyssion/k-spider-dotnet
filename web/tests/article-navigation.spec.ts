import { expect, test, type Page, type Route } from '@playwright/test'
import { article, articleSource } from './fixtures/operations'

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

for (const [name, response] of [
  ['末页已空', { ...second, items: [], total: 1 }],
  ['重复当前文章', { ...second, items: [article] }],
  ['每页条数变化', { ...second, pageSize: 2, total: 3 }],
] as const) {
  test('跨页时' + name + '，保留地址、正文和详情操作', async ({ page }) => {
    const requests: string[] = []
    page.on('request', (request) => {
      const path = new URL(request.url()).pathname
      if (path.startsWith('/api/articles/')) requests.push(path)
    })
    await openResult(page, (route) => route.fulfill({ json: response }))
    const current = page.url()
    const dialog = page.getByRole('dialog')
    const next = dialog.getByRole('button', { name: '下一篇' })
    await next.click()
    await expect(dialog.getByRole('alert')).toContainText('结果已变化')
    await expect(next).toBeEnabled()
    await expect(page).toHaveURL(current)
    await expect(dialog.locator('article')).toHaveText('正文4')
    await expect(dialog.getByRole('button', { name: '核对原文 #12' })).toBeVisible()
    await expect(dialog.getByText('重放此条')).toHaveAttribute('href', '/operations?detail=12')
    expect(requests).toEqual(['/api/articles/4'])
  })
}

test('窄屏键盘跨页和核对原文后，返回上一篇退出原文模式并恢复重放目标', async ({ page }) => {
  await page.setViewportSize({ width: 375, height: 850 })
  await page.route('**/api/raw-data/details/13', (route) =>
    route.fulfill({ json: { ...articleSource, id: 13, recordKey: '第二篇原文' } }),
  )
  await openResult(page, (route) => route.fulfill({ json: second }))
  await page.keyboard.press('Escape')
  await expect(page.getByRole('button', { name: article.title })).toBeFocused()
  await page.keyboard.press('Enter')
  const dialog = page.getByRole('dialog')
  await expect(dialog.locator('article')).toHaveText('正文4')
  await dialog.getByRole('button', { name: '下一篇' }).press('Space')
  await expect(dialog.locator('article')).toHaveText('正文5')
  await expect(page).toHaveURL(/page=2/)
  await dialog.getByRole('button', { name: '核对原文 #13' }).press('Enter')
  await expect(dialog.getByText('第二篇原文', { exact: true })).toBeVisible()
  await expect(dialog.getByText('关联资源')).toHaveAttribute('href', '/raw-data/sources/8')
  await expect(dialog.getByText('重放此条')).toHaveAttribute('href', '/operations?detail=13')
  await dialog.getByRole('button', { name: '上一篇' }).press('Enter')
  await expect(dialog.locator('article')).toHaveText('正文4')
  await expect(dialog.getByText('第二篇原文')).toHaveCount(0)
  await expect(dialog.getByText('重放此条')).toHaveAttribute('href', '/operations?detail=12')
  await expect(page).toHaveURL(/page=1/)
  expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(375)
})

test('普通翻页追加历史，搜索从首页开始，回退恢复已提交的筛选', async ({ page }) => {
  await page.route('**/api/articles?**', (route) => {
    const params = new URL(route.request().url()).searchParams
    const number = Number(params.get('page'))
    const q = params.get('q') ?? ''
    const row = { ...article, title: [q, params.get('status'), number].join('·') }
    return route.fulfill({ json: { items: [row], page: number, pageSize: 1, total: 2 } })
  })
  await page.goto('/articles?q=产业&status=success')
  await expect(page.getByRole('button', { name: '产业·success·1' })).toBeVisible()
  await page.getByRole('button', { name: '下一页' }).click()
  await expect(page.getByRole('button', { name: '产业·success·2' })).toBeVisible()
  const secondPage = page.url()
  await page.getByLabel('关键词').fill('  市场  ')
  await page.getByLabel('加工状态').selectOption('failed')
  await page.getByLabel('关键词').press('Enter')
  await expect(page.getByRole('button', { name: '市场·failed·1' })).toBeVisible()
  expect(new URL(page.url()).searchParams.has('page')).toBe(false)
  await page.goBack()
  await expect(page).toHaveURL(secondPage)
  await expect(page.getByLabel('关键词')).toHaveValue('产业')
  await expect(page.getByLabel('加工状态')).toHaveValue('success')
  await page.goBack()
  await expect(page.getByRole('button', { name: '产业·success·1' })).toBeVisible()
  await expect(page.getByRole('dialog')).toHaveCount(0)
})
