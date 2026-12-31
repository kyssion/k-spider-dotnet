import { expect, test } from '@playwright/test'

/**
 * Live E2E：真实浏览器访问 admin 托管的构建产物，API 直连真实 admin/PostgreSQL。
 *
 * 用户系统已按 ADR 0014 暂缓移除：用例匿名执行，无需凭据。
 * 写操作用例要求 Live 库存在 `测试渠道` 与带 `fixture=live-cancel` 的 pushed 任务夹具。
 */
test.describe('真实后端', () => {
  test('匿名可以打开核心页面', async ({ page }) => {
    await page.goto('/')
    await expect(page.getByRole('heading', { name: '总览' })).toBeVisible()
    await expect(page.getByText('非终态任务')).toBeVisible()

    for (const path of [
      '/api/overview',
      '/api/channels?page=1&pageSize=20',
      '/api/tasks?page=1&pageSize=20',
      '/api/nodes',
      '/api/channel-categories',
    ]) {
      const response = await page.request.get(path)
      expect(response.status(), path).toBe(200)
    }

    await page.getByRole('link', { name: '渠道' }).first().click()
    await expect(page.getByRole('heading', { name: '渠道' })).toBeVisible()

    await page.getByRole('link', { name: '任务' }).first().click()
    await expect(page.getByRole('heading', { name: '任务' })).toBeVisible()

    await page.getByRole('link', { name: '节点' }).first().click()
    await expect(page.getByRole('heading', { name: '节点' })).toBeVisible()
  })

  test('文章与运行保障页面可读取真实接口', async ({ page }) => {
    // 共享 Live 库可能没有文章。仅核对查询与页面，重放写入在隔离库回归。
    for (const path of [
      '/api/articles',
      '/api/article-jobs',
      '/api/article-jobs/history?kind=replay',
      '/api/operations',
    ]) {
      const response = await page.request.get(path)
      expect(response.status(), path).toBe(200)
    }
    await page.goto('/articles')
    await expect(page.getByRole('heading', { name: '文章', exact: true })).toBeVisible()
    await expect(page.getByLabel('关键词')).toBeVisible()
    await page.getByRole('link', { name: '运行保障', exact: true }).first().click()
    await expect(page.getByRole('region', { name: '运行指标' })).toBeVisible()
    await expect(page.getByRole('table', { name: '保留期预览' })).toContainText('测试渠道')
  })

  // 仅自包含包演练固定装载这三份真实原文。普通联调库没有固定文章集。
  if (process.env.K_SPIDER_REHEARSAL_ARTICLES === '1') {
    test('演练库按完整长整数筛选，不误列全部渠道和资源', async ({ page }) => {
      // 这两个编号在固定演练数据中不存在，筛选遗漏时会命中测试渠道与原文。
      const category = '9007199254740993'
      const channel = '9223372036854775807'
      const channels = page.waitForResponse('**/api/channels?*')
      await page.goto('/channels?category=' + category)
      const list = await channels
      expect(list.ok()).toBe(true)
      expect(new URL(list.url()).searchParams.get('categoryId')).toBe(category)
      await expect(page.getByText('没有符合条件的渠道')).toBeVisible()
      const sources = page.waitForResponse('**/api/raw-data/sources?*')
      await page.goto('/raw-data?channelId=' + channel + '&hasDetail=true')
      const resources = await sources
      expect(resources.ok()).toBe(true)
      expect(new URL(resources.url()).searchParams.get('channelId')).toBe(channel)
      await expect(page.getByText('暂无资源')).toBeVisible()
      await page.getByRole('link', { name: '重置', exact: true }).click()
      await expect(page.getByRole('link', { name: /1 条详情/ }).first()).toBeVisible()
    })

    test('演练库分渠道统计保留未适配原文并可直接核对', async ({ page }) => {
      await page.goto('/operations')
      await page.getByText('分渠道文章质量', { exact: true }).click()
      const row = page
        .getByRole('table', { name: '分渠道文章质量' })
        .getByRole('row')
        .filter({ hasText: '测试渠道' })
      await expect(row.getByRole('cell').nth(5)).toHaveText('可读率75%')
      await expect(row.getByRole('cell').nth(4)).toHaveText('当前可读3')
      await expect(row.getByRole('cell').nth(8)).toHaveText('未适配1')
      await row.getByRole('button', { name: '核对详情 #1' }).click()
      await expect(page.getByRole('dialog').locator('pre')).toContainText(
        'hello detail from real postgres',
      )
    })

    test('演练库按短词检索、阅读全文并返回同一份原文', async ({ page }) => {
      await page.goto('/articles')
      await page.getByLabel('发布起日').fill('2026-09-07')
      await page.getByLabel('发布止日').fill('2026-09-07')
      await page.getByLabel('关键词').fill('吴清')
      const result = page.waitForResponse((res) => {
        const url = new URL(res.url())
        return url.pathname === '/api/articles' && url.searchParams.get('q') === '吴清'
      })
      await page.getByRole('button', { name: '搜索' }).click()
      const response = await result
      expect(response.ok()).toBeTruthy()
      const data = await response.json()
      expect(data.total).toBe(1)
      const row = data.items[0]
      expect(row.inputState).toBe('current')
      expect(Date.parse(row.publishedAt)).toBe(Date.parse('2026-09-07T11:44:01Z'))
      expect(row.matchContext).toContain('吴清')
      await expect(page.locator('mark')).toHaveText('吴清')
      expect(row.sourceUrl).toBe('https://www.csrc.gov.cn/csrc/c106311/c7657131/content.shtml')
      await page.getByRole('button', { name: '吴清主席会见沙特投资部助理大臣穆巴拉克' }).click()
      const dialog = page.getByRole('dialog')
      await expect(dialog.locator('article')).toContainText('促进双向投资等议题交换了意见。')
      await expect(dialog.getByRole('link', { name: '访问来源' })).toHaveAttribute(
        'href',
        row.sourceUrl,
      )
      await dialog.getByRole('button', { name: '核对原文 #' + row.detailId }).click()
      await expect(dialog.getByText('请求地址 · ' + row.sourceUrl)).toBeVisible()
      await expect(dialog.locator('pre')).toContainText('吴清主席会见沙特投资部助理大臣穆巴拉克')
      await dialog.getByRole('button', { name: '返回文章' }).click()
      await expect(dialog.locator('article')).toContainText('双方就加强中沙资本市场合作')
      await expect(dialog.getByRole('button', { name: '下一篇' })).toBeDisabled()
      await page.goBack()
      await expect(dialog).toHaveCount(0)
      await expect(page.getByLabel('关键词')).toHaveValue('')
      await page.goForward()
      await expect(page.getByLabel('关键词')).toHaveValue('吴清')
      await expect(dialog).toHaveCount(0)
    })
  }

  test('运行诊断与真实巡检接口一致', async ({ page }) => {
    const catalog = await (await page.request.get('/api/crawler-adapters/catalog')).json()
    expect(catalog.nodeLoads).toHaveLength(catalog.onlineCount)
    const snapshot = await (await page.request.get('/api/operations')).json()
    expect(snapshot.alertItems.map((item: { message: string }) => item.message)).toEqual(
      snapshot.alerts,
    )
    await page.goto('/operations')
    const first = page.waitForResponse((r) => r.url().endsWith('/api/operations/trends?window=24h'))
    await page.getByText('历史趋势').click()
    expect(await (await first).json()).toHaveLength(288)
    const weekly = page.waitForResponse((r) => r.url().endsWith('/api/operations/trends?window=7d'))
    await page.getByLabel('趋势窗口').selectOption('7d')
    const points = await (await weekly).json()
    expect(points).toHaveLength(168)
    // 共享验收环境可能刚启动，空时段与真实零值分别核对。
    const count = points.filter((point: { sampledAt: string | null }) => point.sampledAt).length
    await expect(
      page.getByText(count ? '有效读数 ' + count + ' / 168' : '所选时段暂无巡检样本'),
    ).toBeVisible()
  })

  test('渠道暂停与恢复写入真实后端', async ({ page }) => {
    await page.goto('/channels')
    await expect(page.getByRole('heading', { name: '渠道' })).toBeVisible()

    const row = page.getByRole('row').filter({ hasText: '测试渠道' })
    await expect(row).toBeVisible()

    // 兼容上次失败遗留的 paused 状态：先恢复，再验证暂停/恢复两个写路径。
    const other = await page.context().newPage()
    let paused = false
    try {
      if (await row.getByRole('button', { name: '恢复' }).isVisible()) {
        await row.getByRole('button', { name: '恢复' }).click()
        await expect(row.getByRole('button', { name: '暂停' })).toBeVisible()
      }

      // 第二个窗口保留启用时的表单。即便后台自动刷新，保存仍须核对打开时的数据库版本。
      await other.goto('/channels')
      const oldRow = other.getByRole('row').filter({ hasText: '测试渠道' })
      await oldRow.getByRole('button', { name: '编辑', exact: true }).click()
      const dialog = other.getByRole('dialog')
      await expect(dialog.getByLabel('渠道名称')).toHaveValue('测试渠道')

      // 暂停需二次确认（规格 0003）。
      await row.getByRole('button', { name: '暂停' }).click()
      await expect(page.getByRole('dialog', { name: '暂停渠道「测试渠道」' })).toBeVisible()
      await page.getByRole('button', { name: '确认暂停' }).click()
      paused = true
      await expect(row.getByRole('button', { name: '恢复' })).toBeVisible()
      const saved = other.waitForResponse((res) => res.request().method() === 'PUT')
      await dialog.getByRole('button', { name: '保存', exact: true }).click()
      expect((await saved).status()).toBe(409)
      await expect(dialog.getByRole('alert')).toContainText('渠道已更改')
      await page.reload()
      await expect(row.getByRole('button', { name: '恢复' })).toBeVisible()

      await row.getByRole('button', { name: '恢复' }).click()
      paused = false
      await expect(row.getByRole('button', { name: '暂停' })).toBeVisible()
    } finally {
      await other.close()
      // 断言失败时尽力恢复，避免把共享测试渠道留在 paused。
      if (paused) {
        await row
          .getByRole('button', { name: '恢复' })
          .click()
          .catch(() => undefined)
      }
    }
  })

  test('从真实镜像任务核对节点与状态组合筛选', async ({ page }) => {
    const response = await page.request.get('/api/tasks?page=1&pageSize=100&status=pushed')
    expect(response.status()).toBe(200)
    const list = (await response.json()) as {
      items: Array<{ id: number; nodeId: string; taskDetailJson: string }>
    }
    const task = list.items.find((item) => item.taskDetailJson.includes('live-cancel'))
    expect(task).toBeDefined()
    if (!task) throw new Error('缺少任务夹具')
    const path = '/api/tasks?page=1&pageSize=20&status=pushed&nodeId=' + task.nodeId
    const request = page.waitForResponse((r) => r.url().endsWith(path))
    await page.goto('/tasks?nodeId=' + task.nodeId + '&status=pushed')
    const scoped = await request
    expect(scoped.status()).toBe(200)
    const { items } = (await scoped.json()) as { items: Array<{ nodeId: string; status: string }> }
    expect(items.length).toBeGreaterThan(0)
    expect(items.every((row) => row.nodeId === task.nodeId && row.status === 'pushed')).toBe(true)
    await expect(page.getByLabel('节点编号')).toHaveValue(task.nodeId)
    await expect(page.getByRole('table', { name: '任务列表' })).toContainText('#' + task.id)
  })

  test('取消真实 pushed 任务', async ({ page }) => {
    const listResponse = await page.request.get('/api/tasks?page=1&pageSize=100&status=pushed')
    expect(listResponse.status()).toBe(200)
    const list = (await listResponse.json()) as {
      items: Array<{ id: number; taskDetailJson: string }>
    }
    const task = list.items.find((item) => item.taskDetailJson.includes('live-cancel'))
    expect(task, 'Live 库需要带 fixture=live-cancel 的 pushed 任务夹具').toBeTruthy()

    await page.goto(`/tasks?status=pushed&task=${task?.id}`)
    await expect(page.getByRole('dialog')).toBeVisible()
    await page.getByRole('button', { name: '确认取消' }).click()
    await expect(page.getByRole('dialog')).toBeHidden()

    await expect
      .poll(async () => {
        const response = await page.request.get('/api/tasks?page=1&pageSize=100&status=cancelled')
        if (response.status() !== 200) {
          return false
        }
        const body = (await response.json()) as { items: Array<{ id: number }> }
        return body.items.some((item) => item.id === task?.id)
      })
      .toBe(true)
  })
})
