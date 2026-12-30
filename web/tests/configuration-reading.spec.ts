import { test, expect, type Page } from '@playwright/test'

const category = { id: 3, name: '资讯', parentId: null, path: 'news', status: 'active', sortNo: 0 }
const channel = {
  id: 5,
  channelName: '每日速报',
  categoryId: 3,
  sourceAdapter: 'feed',
  detailAdapter: 'body',
  status: 'paused',
  scheduleJson: '{}',
  extraJson: '{}',
  writeMode: 'skip',
  retentionDays: null,
  createTime: '2026-12-10T01:00:00Z',
  updateTime: '2026-12-11T01:00:00Z',
}

/** 拦截控制台共用目录，测试只访问本地预览服务。 */
async function directory(page: Page) {
  await page.route('**/api/channel-categories', (route) => route.fulfill({ json: [category] }))
  await page.route('**/api/channels?*', (route) =>
    route.fulfill({ json: { items: [channel], total: 1, page: 1, pageSize: 100 } }),
  )
  await page.route('**/api/crawler-adapters', (route) =>
    route.fulfill({
      json: [
        { code: 'feed', name: '信息流', type: 'source' },
        { code: 'body', name: '全文', type: 'detail' },
      ],
    }),
  )
}

test('构建产物保留侧栏覆盖、抽屉阴影和键盘焦点', async ({ page }) => {
  await directory(page)
  await page.goto('/channels')
  const collapse = page.getByRole('button', { name: '收起侧栏' })
  await expect(collapse).toHaveCSS('justify-content', 'flex-start')
  await expect(collapse).toHaveCSS('column-gap', '12px')
  await collapse.click()
  const link = page.getByRole('navigation', { name: '主导航' }).getByRole('link', { name: '渠道' })
  await expect(link).toHaveCSS('padding-left', '0px')
  await expect(link.locator('svg')).toHaveCSS('width', '19px')
  await page.getByRole('button', { name: '新建分类' }).click()
  const drawer = page.getByRole('dialog')
  await expect(drawer).toHaveCSS('box-shadow', /20px 25px/)
  const field = drawer.getByLabel('分类名称')
  await field.focus()
  await page.keyboard.press('ArrowLeft')
  await expect(field).toHaveCSS('box-shadow', /0px 0px 0px 2px/)
  await expect(field).toHaveCSS('box-shadow', /0px 1px 3px/)
})

test('新建子分类，冲突时保留输入并可重试', async ({ page }) => {
  await directory(page)
  let writes = 0
  await page.route('**/api/channel-categories', (route) => {
    if (route.request().method() === 'GET') return route.fallback()
    expect(route.request().postDataJSON()).toEqual({
      parentId: 3,
      name: '快讯',
      status: 'active',
      sortNo: 2,
    })
    writes++
    return writes === 1
      ? route.fulfill({ status: 409, json: { error: 'conflict', message: '路径重名' } })
      : route.fulfill({ status: 201, json: { id: 7 } })
  })
  await page.goto('/channels?category=3')
  await page.getByRole('button', { name: '新建分类' }).click()
  const form = page.getByRole('dialog')
  await expect(form.getByLabel('上级分类')).toHaveValue('3')
  await form.getByLabel('分类名称').fill('快讯')
  await form.getByLabel('排序值').fill('2')
  await form.getByRole('button', { name: '保存', exact: true }).click()
  await expect(form.getByRole('alert')).toHaveText('路径重名')
  await expect(form.getByLabel('分类名称')).toHaveValue('快讯')
  await form.getByRole('button', { name: '保存', exact: true }).click()
  await expect(page).toHaveURL(/category=7/)
  expect(writes).toBe(2)
})

test('渠道表单验证扩展参数，提交目录编码与调度，删除需确认', async ({ page }) => {
  await directory(page)
  const writes: string[] = []
  await page.route('**/api/channels', (route) => {
    writes.push(route.request().method())
    expect(route.request().postDataJSON()).toEqual({
      categoryId: 3,
      channelName: '午报',
      sourceAdapter: 'feed',
      detailAdapter: 'body',
      status: 'paused',
      scheduleJson: '{"enabled":true,"interval_seconds":90}',
      extraJson: '{}',
      retentionDays: 7,
      writeMode: 'append',
    })
    return route.fulfill({ status: 201, json: { id: 8 } })
  })
  await page.route('**/api/channels/8', (route) =>
    route.fulfill({ json: { ...channel, id: 8, channelName: '午报' } }),
  )
  await page.route('**/api/channels/5', (route) => {
    writes.push(route.request().method())
    return route.fulfill({
      status: 409,
      json: { error: 'conflict', message: '已有资源，请改用退役' },
    })
  })
  await page.goto('/channels?category=3')
  await page.getByRole('button', { name: '新建渠道' }).click()
  const form = page.getByRole('dialog')
  await form.getByLabel('渠道名称').fill('午报')
  await form.getByLabel('详情适配器').selectOption('body')
  await form.getByLabel('写入模式').selectOption('append')
  await form.getByLabel('保留天数').fill('7')
  await form.getByLabel('启用定时调度').check()
  await form.getByLabel('调度间隔').fill('90')
  await form.getByLabel(/扩展参数/).fill('[]')
  await form.getByRole('button', { name: '保存', exact: true }).click()
  await expect(form.getByRole('alert')).toContainText('JSON 对象')
  expect(writes).toEqual([])
  await form.getByLabel(/扩展参数/).fill('{}')
  await form.getByRole('button', { name: '保存', exact: true }).click()
  await expect(form).toHaveCount(0)
  await expect(page.getByRole('heading', { name: '午报' })).toBeVisible()
  await expect(page.getByText('浏览资源')).toHaveAttribute('href', '/raw-data?channelId=8')
  await page.getByText('返回列表').click()
  await page.getByRole('button', { name: '删除', exact: true }).click()
  expect(writes).toEqual(['POST'])
  await form.getByText('确认删除').click()
  await expect(form.getByRole('alert')).toContainText('已有资源')
  expect(writes).toEqual(['POST', 'DELETE'])
})

test('筛选并阅读多条详情，HTML 保持纯文本且二进制可下载，返回保留筛选', async ({ page }) => {
  await directory(page)
  const raw = {
    adapter: 'feed',
    createTime: channel.createTime,
    updateTime: channel.updateTime,
    execStatus: 'success',
    dataStatus: 'normal',
    rawSize: 2,
  }
  const source = {
    ...raw,
    id: 11,
    channelId: 5,
    channelName: channel.channelName,
    recordKey: 'a&b',
    detailCount: 2,
  }
  const details = [12, 13].map((id) => ({
    ...raw,
    id,
    sourceId: 11,
    adapter: 'body',
    fetchUrl: 'https://example.test/' + id,
    recordKey: '正文' + id,
  }))
  const requests: URL[] = []
  await page.route('**/api/raw-data/**', (route) => {
    expect(route.request().method()).toBe('GET')
    const url = new URL(route.request().url())
    requests.push(url)
    const path = url.pathname
    if (path.endsWith('/sources'))
      return route.fulfill({ json: { items: [source], page: 1, pageSize: 20, total: 1 } })
    if (path.endsWith('/details'))
      return route.fulfill({ json: { items: details, page: 1, pageSize: 20, total: 2 } })
    const item = path.endsWith('/11') ? source : details.find((d) => path.endsWith('/' + d.id))
    const rawBase64 =
      item === source
        ? btoa('{}')
        : item === details[0]
          ? btoa('<img src=x onerror="alert(1)">')
          : '/wA='
    return route.fulfill({ json: { ...item, rawEncoding: 'base64', rawBase64 } })
  })
  await page.goto('/raw-data?channelId=5')
  await page.getByLabel('关联详情').selectOption('true')
  await page.getByText(/时间范围、适配器/).click()
  await page.getByLabel(/资源键/).fill('a&b')
  await page.getByRole('button', { name: '筛选' }).click()
  await expect(page.getByRole('link', { name: /2 条详情/ })).toHaveAttribute(
    'href',
    /recordKey=a%26b/,
  )
  await expect(page.getByRole('link', { name: /2 条详情/ })).toBeVisible()
  expect(
    requests.some(
      (url) =>
        url.searchParams.get('recordKey') === 'a&b' &&
        url.searchParams.get('hasDetail') === 'true' &&
        url.searchParams.get('channelId') === '5',
    ),
  ).toBe(true)
  expect(requests.every((url) => url.pathname.endsWith('/sources'))).toBe(true)
  await page.getByRole('link', { name: /2 条详情/ }).click()
  await expect(page.getByText('查看原文')).toBeVisible()
  const choice = page.getByLabel(/阅读内容/)
  await choice.selectOption('12')
  await expect(page.locator('pre')).toContainText('<img src=x')
  await expect(page.locator('pre img')).toHaveCount(0)
  await expect(page.getByText(/example.test\/12/)).toBeVisible()
  await choice.selectOption('13')
  await expect(page.locator('pre')).toContainText('ff 00')
  const downloaded = page.waitForEvent('download')
  await page.getByText('下载原始文件').click()
  const download = await downloaded
  expect(download.suggestedFilename()).toBe('detail-13.bin')
  expect(await (await download.createReadStream()).toArray()).toEqual([Buffer.from([255, 0])])
  await page.setViewportSize({ width: 390, height: 844 })
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true)
  await page.getByText('返回列表').click()
  await expect(page.getByLabel(/资源键/)).toHaveValue('a&b')
  await expect(page.getByLabel('关联详情')).toHaveValue('true')
})

test('资源列表区分加载失败和空数据，重试沿用筛选', async ({ page }) => {
  await directory(page)
  let calls = 0
  await page.route('**/api/raw-data/sources?*', (route) => {
    expect(new URL(route.request().url()).searchParams.get('hasDetail')).toBe('false')
    return ++calls === 1
      ? route.fulfill({ status: 400, json: { error: 'validation', message: '时间范围无效' } })
      : route.fulfill({ json: { page: 1, pageSize: 20, total: 0, items: [] } })
  })
  await page.goto('/raw-data?hasDetail=false')
  await expect(page.getByRole('alert')).toContainText('时间范围无效')
  await expect(page.getByText('暂无资源')).toHaveCount(0)
  await page.getByText('重试').click()
  await expect(page.getByText('暂无资源')).toBeVisible()
  expect(calls).toBe(2)
})

test('目录只提供 HTML 详情时，默认配对、能力预览和提交规则一致', async ({ page }) => {
  await directory(page)
  const options = [
    { code: 'web.json.list', type: 'source', name: 'JSON 列表' },
    { code: 'web.html.detail', type: 'detail', name: 'HTML 详情' },
  ]
  await page.route('**/api/crawler-adapters', (route) => route.fulfill({ json: options }))
  await page.route('**/api/crawler-adapters/catalog', (route) =>
    route.fulfill({
      json: {
        onlineCount: 1,
        reportedCount: 1,
        items: options.map((item) => ({ ...item, supportingNodeIds: ['a'] })),
        executionNodes: [{ nodeId: 'a', executionVersion: 1, allowedHosts: ['feed.example.org'] }],
      },
    }),
  )
  await page.route('**/api/channels', (route) =>
    route.fulfill({ status: 409, json: { error: 'conflict', message: '渠道重名' } }),
  )
  await page.goto('/channels?category=3')
  await page.getByRole('button', { name: '新建渠道' }).click()
  const form = page.getByRole('dialog')
  // 不能手选详情或套用预设，否则会掩盖浏览器自动选中首项与表单内部状态的偏差。
  await expect(form.getByLabel('详情适配器')).toHaveValue('web.html.detail')
  await form.getByLabel('渠道名称').fill('混合格式')
  await form.getByLabel('列表入口 URL').fill('https://feed.example.org/news')
  await form.getByLabel('列表数组路径').fill('$.data')
  await form.getByLabel('详情链接字段').fill('url')
  await form.getByLabel('详情正文选择器').fill('#body')
  await expect(form.getByText('1 个在线节点可执行')).toBeVisible()
  const request = page.waitForRequest('**/api/channels')
  await form.getByRole('button', { name: '保存', exact: true }).click()
  await expect(form.getByRole('alert')).toHaveText('渠道重名')
  const input = (await request).postDataJSON()
  expect(input).toMatchObject({ sourceAdapter: 'web.json.list', detailAdapter: 'web.html.detail' })
  expect(JSON.parse(input.extraJson).crawl).toMatchObject({
    item_path: '$.data',
    detail_path: '#body',
  })
  await expect(form.getByLabel('详情正文选择器')).toHaveValue('#body')
})

test('配置 JSON 分页与 HTML 详情，按同一节点匹配能力', async ({ page }) => {
  await directory(page)
  const options = [
    { code: 'web.json.list', type: 'source', name: 'JSON 列表' },
    { code: 'web.json.detail', type: 'detail', name: 'JSON 详情' },
    { code: 'web.html.detail', type: 'detail', name: 'HTML 详情' },
  ]
  await page.route('**/api/crawler-adapters', (route) => route.fulfill({ json: options }))
  await page.route('**/api/crawler-adapters/catalog', (route) =>
    route.fulfill({
      json: {
        onlineCount: 2,
        reportedCount: 2,
        items: options.map((item) => ({
          ...item,
          supportingNodeIds: item.type === 'source' ? ['a', 'b'] : ['a'],
        })),
        executionNodes: [
          {
            nodeId: 'a',
            executionVersion: 1,
            allowedHosts: ['feed.example.org', 'news.example.org'],
          },
          {
            nodeId: 'b',
            executionVersion: 1,
            allowedHosts: ['feed.example.org', 'other.example.org'],
          },
        ],
      },
    }),
  )
  let extraJson = ''
  await page.route('**/api/channels', (route) => {
    const input = route.request().postDataJSON()
    extraJson = input.extraJson
    expect(input.sourceAdapter).toBe('web.json.list')
    expect(input.detailAdapter).toBe('web.html.detail')
    return route.fulfill({ status: 201, json: { id: 9 } })
  })
  await page.route('**/api/channels/9', (route) =>
    route.fulfill({
      json: {
        ...channel,
        id: 9,
        sourceAdapter: 'web.json.list',
        detailAdapter: 'web.html.detail',
        extraJson,
      },
    }),
  )
  await page.goto('/channels?category=3')
  await page.getByRole('button', { name: '新建渠道' }).click()
  const form = page.getByRole('dialog')
  await form.getByLabel('渠道名称').fill('组合采集')
  await form.getByLabel('详情适配器').selectOption('web.html.detail')
  await form.getByLabel('列表入口 URL').fill('https://feed.example.org/page/1')
  await form.getByLabel('列表数组路径').fill('$.result.data')
  await form.getByLabel('详情链接字段').fill('url')
  await form.getByLabel('详情正文选择器').fill('#body')
  await form.getByLabel('详情域名').fill('other.example.org')
  await expect(form.getByText(/暂无匹配节点/)).toBeVisible()
  await form.getByText('逐节点核对能力').click()
  await expect(form.getByText(/未允许 other.example.org/)).toHaveCount(1)
  await expect(form.getByText(/缺详情适配器 web.html.detail/)).toHaveCount(1)
  await form.getByLabel('详情域名').fill('news.example.org')
  await expect(form.getByText('1 个在线节点可执行')).toBeVisible()
  await expect(form.getByText('· 能力匹配', { exact: false })).toHaveCount(1)
  await form.getByLabel('最多页数').fill('2')
  await form.getByLabel('每轮批量上限').fill('5')
  await form.getByLabel('分页地址模板').fill('https://feed.example.org/page/2')
  await form.getByText('保存', { exact: true }).click()
  await expect(form.getByRole('alert')).toContainText('{page}')
  await form.getByLabel('分页地址模板').fill('https://feed.example.org/page/{page}')
  await form.getByText('保存', { exact: true }).click()
  await expect(form).toHaveCount(0)
  expect(JSON.parse(extraJson)).toEqual({
    crawl: {
      list_url: 'https://feed.example.org/page/1',
      item_path: '$.result.data',
      link_path: 'url',
      detail_path: '#body',
      detail_host: 'news.example.org',
      page_url: 'https://feed.example.org/page/{page}',
      max_pages: 2,
      batch_limit: 5,
      interval_ms: 1000,
      timeout_seconds: 30,
    },
  })
  await expect(page.getByText('最多 2 页 · 每轮 5 条')).toBeVisible()
  await expect(page.getByText('1 个在线节点可执行')).toBeVisible()
})

test('编辑渠道保留打开时的微秒版本，暂停冲突后仍可核对输入', async ({ page }) => {
  await directory(page)
  const updateTime = '2026-12-11T01:00:00.123456Z'
  await page.route('**/api/channels?*', (route) =>
    route.fulfill({
      json: { items: [{ ...channel, updateTime }], total: 1, page: 1, pageSize: 100 },
    }),
  )
  await page.route('**/api/channels/5', (route) => {
    expect(route.request().method()).toBe('PUT')
    expect(route.request().postDataJSON().expectedUpdateTime).toBe(updateTime)
    return route.fulfill({ status: 409, json: { error: 'conflict', message: '渠道已更改' } })
  })
  await page.goto('/channels?category=3')
  await page.getByRole('button', { name: '编辑', exact: true }).click()
  const dialog = page.getByRole('dialog')
  await dialog.getByLabel('渠道名称').fill('保留输入')
  await dialog.getByRole('button', { name: '保存', exact: true }).click()
  await expect(dialog.getByRole('alert')).toHaveText('渠道已更改')
  await expect(dialog.getByLabel('渠道名称')).toHaveValue('保留输入')
})

test('渠道冲突后列表重读失败仍保留草稿，取消后可重试读取', async ({ page }) => {
  await directory(page)
  let reads = 0
  await page.route('**/api/channels?*', (route) => {
    if (++reads === 2)
      return route.fulfill({ status: 409, json: { error: 'conflict', message: '列表已变更' } })
    return route.fulfill({ json: { items: [channel], total: 1, page: 1, pageSize: 20 } })
  })
  await page.route('**/api/channels/5', (route) =>
    route.fulfill({ status: 409, json: { error: 'conflict', message: '更新冲突' } }),
  )
  await page.goto('/channels')
  await page.getByRole('button', { name: '编辑', exact: true }).click()
  const dialog = page.getByRole('dialog')
  await dialog.getByLabel('渠道名称').fill('待核对草稿')
  await dialog.getByRole('button', { name: '保存' }).click()
  await expect(dialog.getByRole('alert')).toHaveText('更新冲突')
  await expect(dialog.getByLabel('渠道名称')).toHaveValue('待核对草稿')
  await page.keyboard.press('Escape')
  await expect(page.getByRole('alert')).toContainText('列表已变更')
  await page.getByRole('button', { name: '重试' }).click()
  await expect(page.getByRole('button', { name: '编辑', exact: true })).toBeVisible()
})
