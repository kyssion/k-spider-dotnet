import { test, expect } from '@playwright/test'
import { article, metrics, updatedAt } from './fixtures/operations'

test('搜索文章并核对原文，重放须确认详情编号而非文章编号', async ({ page }) => {
  let requests = 0
  await page.route('**/api/articles?**', (route) => {
    const url = new URL(route.request().url())
    const matches =
      url.searchParams.get('q') === '产业' && url.searchParams.get('channelId') === '2'
    return route.fulfill({
      json: { items: matches ? [article] : [], total: matches ? 1 : 0, page: 1, pageSize: 20 },
    })
  })
  await page.route('**/api/articles/4', (route) =>
    route.fulfill({ json: { ...article, body: '正文 <script>标签</script>' } }),
  )
  await page.route('**/api/raw-data/details/12', (route) =>
    route.fulfill({
      json: {
        id: 12,
        sourceId: 8,
        recordKey: 'original',
        rawEncoding: 'base64',
        rawBase64: 'YWJj',
        rawSize: 3,
        fetchUrl: article.sourceUrl,
        adapter: 'web.html.detail',
        execStatus: 'success',
        dataStatus: 'normal',
        createTime: updatedAt,
        updateTime: updatedAt,
      },
    }),
  )
  await page.route('**/api/operations', (route) => route.fulfill({ json: metrics }))
  await page.route('**/api/article-jobs', (route) => {
    if (route.request().method() === 'POST') {
      requests++
      expect(route.request().postDataJSON()).toEqual({
        fromId: 12,
        toId: 12,
        requestId: expect.stringMatching(/^[0-9a-f-]{36}$/),
      })
      return route.fulfill({ status: 202, json: { id: 15 } })
    }
    return route.fulfill({ json: [] })
  })
  await page.route('**/api/article-jobs/history?**', (route) => {
    const match = new URL(route.request().url()).searchParams.get('id') === '15'
    const items =
      requests && match
        ? [
            {
              id: 15,
              kind: 'replay',
              status: 'queued',
              fromId: 12,
              toId: 12,
              succeeded: 0,
              failed: 0,
              lastId: 0,
              skipped: 0,
              updatedAt,
            },
          ]
        : []
    return route.fulfill({ json: { items, total: items.length, page: 1, pageSize: 10 } })
  })
  await page.goto('/articles')
  await page.getByLabel('关键词').fill('产业')
  await page.getByLabel('渠道编号').fill('2')
  await page.getByRole('button', { name: '搜索' }).click()
  await page.getByRole('button', { name: article.title }).click()
  await expect(page.getByText('正文 <script>标签</script>')).toBeVisible()
  await page.getByRole('button', { name: '核对原文 #12' }).click()
  await expect(page.getByText('original', { exact: true })).toBeVisible()
  await page.getByRole('link', { name: '重放此条' }).click()
  await expect(page.getByLabel('起始详情编号')).toHaveValue('12')
  await expect(page.getByText(metrics.alerts[0])).toBeVisible()
  await expect(page.getByRole('table', { name: '保留期预览' })).toContainText('30 天')
  await page.getByRole('button', { name: '提交重放' }).click()
  await page.getByRole('button', { name: '取消' }).click()
  expect(requests).toBe(0)
  await page.getByLabel('结束详情编号').fill('11')
  await page.getByRole('button', { name: '提交重放' }).click()
  await expect(page.getByRole('alert')).toContainText('结束编号不能小于')
  await page.getByLabel('结束详情编号').fill('12')
  await page.getByRole('button', { name: '提交重放' }).click()
  await page.getByRole('button', { name: '确认重放' }).click()
  await expect(page.getByText('重放作业 #15 已入队')).toBeVisible()
  await expect(page.getByLabel('作业编号')).toHaveValue('15')
  await expect(page.getByText('等待处理')).toBeVisible()
  expect(requests).toBe(1)
})

test('重放丢失回执后沿用编号，成功后再提交使用新编号', async ({ page }) => {
  const keys: string[] = []
  await page.route('**/api/operations', (route) => route.fulfill({ json: metrics }))
  await page.route('**/api/article-jobs/history?**', (route) =>
    route.fulfill({ json: { items: [], total: 0, page: 1, pageSize: 10 } }),
  )
  await page.route('**/api/article-jobs', (route) => {
    keys.push(route.request().postDataJSON().requestId)
    if (keys.length === 1) return route.abort()
    return route.fulfill({ status: 202, json: { id: keys.length } })
  })
  await page.goto('/operations?detail=12')
  for (let i = 1; i <= 3; i++) {
    await page.getByLabel('起始详情编号').fill('12')
    await page.getByLabel('结束详情编号').fill('12')
    await page.getByRole('button', { name: '提交重放' }).click()
    await page.getByRole('button', { name: '确认重放' }).click()
    if (i === 1) {
      await expect(page.getByRole('dialog').getByRole('alert')).toBeVisible()
      await page.getByRole('button', { name: '取消' }).click()
    } else {
      await expect(page.getByLabel('作业编号')).toHaveValue(String(i))
    }
  }
  expect(keys).toHaveLength(3)
  expect(keys[0]).toBeTruthy()
  expect(keys[0]).toBe(keys[1])
  expect(keys[2]).not.toBe(keys[1])
})

test('重放收到不完整的成功回执，保留原编号直到人工核对成功', async ({ page }) => {
  const requests: string[] = []
  await page.route('**/api/operations', (route) => route.fulfill({ json: metrics }))
  await page.route('**/api/article-jobs/history?**', (route) =>
    route.fulfill({ json: { items: [], total: 0, page: 1, pageSize: 10 } }),
  )
  await page.route('**/api/article-jobs', (route) => {
    requests.push(route.request().postDataJSON().requestId)
    return route.fulfill({ status: 202, json: requests.length === 1 ? {} : { id: 42 } })
  })

  await page.goto('/operations?detail=12')
  await page.getByRole('button', { name: '提交重放' }).click()
  await page.getByRole('button', { name: '确认重放' }).click()
  await expect(page.getByRole('dialog').getByRole('alert')).toBeVisible()
  await expect(page.getByLabel('作业编号')).toHaveValue('')
  await page.reload()
  await page.getByRole('button', { name: '核对 #12 至 #12' }).click()
  expect(requests).toHaveLength(1)
  await page.getByRole('button', { name: '确认重放' }).click()
  await expect(page.getByLabel('作业编号')).toHaveValue('42')
  await expect(page.getByText('尚未收到回执')).toHaveCount(0)
  expect(requests[0]).toBeTruthy()
  expect(requests).toEqual([requests[0], requests[0]])
})

test('重放回执丢失后刷新与离开页面，按区间核对且不自动重发', async ({ page }) => {
  const keys: string[] = []
  await page.route('**/api/operations', (route) => route.fulfill({ json: metrics }))
  await page.route('**/api/article-jobs/history?**', (route) =>
    route.fulfill({ json: { items: [], total: 0, page: 1, pageSize: 10 } }),
  )
  await page.route('**/api/article-jobs', (route) => {
    const { fromId, toId, requestId } = route.request().postDataJSON()
    expect(fromId).toBe(12)
    expect(toId).toBe(keys.length === 1 ? 13 : 12)
    keys.push(requestId)
    if (keys.length < 3) return route.abort()
    return route.fulfill({ status: 202, json: { id: keys.length + 40 } })
  })
  await page.goto('/operations?detail=12')
  const confirm = async () => {
    await page.getByRole('button', { name: '提交重放' }).click()
    await page.getByRole('button', { name: '确认重放' }).click()
  }
  await confirm()
  await expect(page.getByRole('dialog').getByRole('alert')).toBeVisible()
  await page.reload()
  await page.getByLabel('结束详情编号').fill('13')
  expect(keys).toHaveLength(1)
  await confirm()
  await expect(page.getByRole('dialog').getByRole('alert')).toBeVisible()
  // 等待中转页真正读完列表，避免仅凭跳转速度取消请求而漏测离开面板。
  await page.route('**/api/tasks?**', (route) =>
    route.fulfill({ json: { items: [], total: 0, page: 1, pageSize: 20 } }),
  )
  await page.goto('/tasks')
  await expect(page.getByText('暂无任务', { exact: true })).toBeVisible()
  await page.goto('/operations?detail=12')
  await expect(page.getByLabel('结束详情编号')).toHaveValue('12')
  await expect(page.getByRole('button', { name: '核对 #12 至 #13' })).toBeVisible()
  expect(keys).toHaveLength(2)
  await confirm()
  await expect(page.getByLabel('作业编号')).toHaveValue('43')
  await expect(page.getByText('重放作业 #43 已核对，请查看当前进度')).toBeVisible()
  await expect(page.getByRole('button', { name: '核对 #12 至 #12' })).toHaveCount(0)
  await page.getByRole('button', { name: '核对 #12 至 #13' }).click()
  await expect(page.getByRole('dialog')).toContainText('原请求编号')
  await page.getByRole('button', { name: '取消' }).click()
  expect(keys[0]).toBeTruthy()
  expect(keys[1]).not.toBe(keys[0])
  expect(keys[2]).toBe(keys[0])
  await page.reload()
  await confirm()
  await expect(page.getByLabel('作业编号')).toHaveValue('44')
  expect(keys[3]).not.toBe(keys[0])
})

test('会话存储被禁用时保留当前面板重试能力并提示刷新风险', async ({ page }) => {
  await page.addInitScript(() => {
    Object.defineProperty(window, 'sessionStorage', {
      get() {
        throw new DOMException('拒绝存储', 'SecurityError')
      },
    })
  })
  const keys: string[] = []
  await page.route('**/api/operations', (route) => route.fulfill({ json: metrics }))
  await page.route('**/api/article-jobs/history?**', (route) =>
    route.fulfill({ json: { items: [], total: 0, page: 1, pageSize: 10 } }),
  )
  await page.route('**/api/article-jobs', (route) => {
    keys.push(route.request().postDataJSON().requestId)
    return route.abort()
  })
  await page.goto('/operations?detail=12')
  await expect(page.getByText(/会话存储不可用/)).toBeVisible()
  await page.getByRole('button', { name: '提交重放' }).click()
  for (let i = 0; i < 2; i++) {
    await page.getByRole('button', { name: '确认重放' }).click()
    await expect(page.getByRole('dialog').getByRole('alert')).toBeVisible()
    await page.getByRole('button', { name: '取消' }).click()
    if (i === 0) await page.getByRole('button', { name: '核对 #12 至 #12' }).click()
  }
  expect(keys).toHaveLength(2)
  expect(keys[0]).toBeTruthy()
  expect(keys[1]).toBe(keys[0])
})
