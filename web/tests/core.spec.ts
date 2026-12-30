import { test, expect } from '@playwright/test'

/** 总览 mock：覆盖 KPI、状态计数与最近失败。 */
const OVERVIEW = {
  generatedAt: '2026-11-10T12:00:00Z',
  channels: { total: 2, active: 1, paused: 1, retired: 0 },
  tasks: {
    total: 3,
    byStatus: {
      pushing: 0,
      push_failed: 1,
      pushed: 0,
      running: 1,
      run_failed: 0,
      success: 1,
      abandoned: 0,
      cancelled: 0,
    },
  },
  nodes: { total: 3, online: 2, offline: 1 },
  recentFailures: [
    {
      taskId: 7,
      channelId: 1,
      nodeId: '11111111-1111-1111-1111-111111111111',
      status: 'push_failed',
      failCount: 1,
      lastError: 'network down',
      updatedAt: '2026-11-10T11:59:00Z',
    },
  ],
}

/** 渠道列表 mock：包含一个 active 渠道供暂停操作。 */
const CHANNELS = {
  items: [
    {
      id: 1,
      categoryId: 2,
      channelName: '测试渠道',
      sourceAdapter: 'test.source',
      detailAdapter: 'test.detail',
      writeMode: 'overwrite',
      retentionDays: 30,
      status: 'active',
      scheduleJson: '{"enabled":true,"interval_seconds":60}',
      extraJson: '{}',
      createTime: '2026-11-01T00:00:00Z',
      updateTime: '2026-11-10T11:00:00Z',
    },
  ],
  page: 1,
  pageSize: 20,
  total: 1,
}

/** 分类树 mock：站点 → 模块两级。 */
const CATEGORIES = [
  { id: 1, parentId: null, name: '测试站点', path: 'test', sortNo: 0, status: 'active' },
  { id: 2, parentId: 1, name: '测试模块', path: 'test/module', sortNo: 0, status: 'active' },
]

/** 任务 mock：一个 running 任务用于取消确认。 */
const TASKS = {
  items: [
    {
      id: 1,
      nodeId: '11111111-1111-1111-1111-111111111111',
      taskType: 'channel_round',
      taskDetailJson: '{"channel_id":1}',
      status: 'running',
      extraJson: '{"fail_count":0}',
      createTime: '2026-11-10T11:00:00Z',
      updateTime: '2026-11-10T11:01:00Z',
    },
  ],
  page: 1,
  pageSize: 20,
  total: 1,
}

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

test('匿名用户可以直达总览', async ({ page }) => {
  let reads = 0
  await page.route('**/api/overview', (route) => {
    reads++
    return route.fulfill({
      status: 200,
      contentType: 'application/json',
      body: JSON.stringify(OVERVIEW),
    })
  })

  await page.goto('/')

  await expect(page.getByRole('heading', { name: '总览' })).toBeVisible()
  await expect(page.getByText('非终态任务')).toBeVisible()
  await expect(page.getByRole('link', { name: /非终态任务/ })).toContainText(/非终态任务\s*2/)
  await expect(page.getByText('最近失败任务')).toBeVisible()
  await expect(page.getByText('更新于', { exact: false })).toContainText('20:00:00')
  await page.getByRole('combobox', { name: '展示时区' }).selectOption('UTC')
  await expect(page.getByText('更新于', { exact: false })).toContainText('12:00:00')
  expect(reads).toBe(1)
  const nodes = page.getByRole('region', { name: '节点概况' })
  await expect(nodes).toContainText(/在线节点\s*2\s*\/\s*3/)
  await expect(nodes).toContainText(/离线节点\s*1/)
  await expect(page.getByRole('link', { name: '查看节点' })).toHaveAttribute('href', '/nodes')
  await expect(page.getByRole('link', { name: '#7' })).toHaveAttribute(
    'href',
    '/tasks?status=push_failed&task=7',
  )
  await page.route(/\/api\/tasks\?/, (route) => route.fulfill({ json: TASKS }))
  await page.getByRole('link', { name: /^运行中\s*1$/ }).click()
  await expect(page).toHaveURL(/\/tasks\?status=running$/)
  await expect(page.getByRole('combobox', { name: '状态' })).toHaveValue('running')
})

test('总览失败任务进入详情，关闭后保留状态筛选', async ({ page }) => {
  let detailReads = 0
  await page.route('**/api/tasks/7', (route) => {
    detailReads++
    return route.fulfill({ status: 404, json: { error: 'not_found' } })
  })
  await page.route('**/api/overview', (route) => route.fulfill({ json: OVERVIEW }))
  await page.route(/\/api\/tasks\?.*status=push_failed/, (route) =>
    route.fulfill({
      json: {
        ...TASKS,
        items: [
          {
            ...TASKS.items[0],
            id: 7,
            status: 'push_failed',
            extraJson: '{"fail_count":1,"last_error":"network down"}',
          },
        ],
      },
    }),
  )
  await page.goto('/')
  await page.getByRole('link', { name: '#7' }).click()
  const task = page.getByRole('dialog', { name: '任务 #7' })
  await expect(task).toContainText('network down')
  expect(detailReads).toBe(0)
  await page.keyboard.press('Escape')
  await expect(task).toBeHidden()
  await expect(page).toHaveURL(/\/tasks\?status=push_failed$/)
  await expect(page.getByRole('combobox', { name: '状态' })).toHaveValue('push_failed')
  await page.goBack()
  await expect(page.getByRole('heading', { name: '总览' })).toBeVisible()
})

test('失败任务已移出当前页时按 ID 重试，终态不显示取消操作', async ({ page }) => {
  await page.route('**/api/overview', (route) => route.fulfill({ json: OVERVIEW }))
  await page.route(/\/api\/tasks\?.*status=push_failed/, (route) =>
    route.fulfill({
      json: { ...TASKS, items: [{ ...TASKS.items[0], id: 21, status: 'push_failed' }] },
    }),
  )
  // 任务可能在总览生成后已重试成功，详情以单条查询为准，不能套用列表首行的操作。
  let reads = 0
  await page.route('**/api/tasks/7', (route) => {
    reads++
    return reads === 1
      ? route.fulfill({ status: 404, json: { error: 'not_found' } })
      : route.fulfill({ json: { ...TASKS.items[0], id: 7, status: 'success' } })
  })
  await page.goto('/')
  await page.getByRole('link', { name: '#7' }).click()
  const task = page.getByRole('dialog', { name: '任务 #7' })
  await expect(task.getByRole('alert')).toContainText('任务不存在')
  await expect(task.getByRole('button', { name: '确认取消' })).toHaveCount(0)
  await task.getByRole('button', { name: '重试' }).click()
  await expect(task.getByText('成功', { exact: true })).toBeVisible()
  await expect(task.getByRole('button', { name: '确认取消' })).toHaveCount(0)
  expect(reads).toBe(2)
  await page.keyboard.press('Escape')
  await expect(page).toHaveURL(/\/tasks\?status=push_failed$/)
  await expect(page.getByText('#21', { exact: true })).toBeVisible()
})

test('刷新失败保留上次快照并提示数据未更新', async ({ page }) => {
  await page.route('**/api/overview', (route) => route.fulfill({ json: OVERVIEW }))
  await page.goto('/')
  const failures = page.getByRole('table', { name: '最近失败任务' })
  await expect(failures).toContainText('network down')
  await page.route('**/api/overview', (route) =>
    route.fulfill({ status: 404, json: { error: 'not_found', message: '读取失败' } }),
  )
  await page.getByRole('button', { name: '刷新' }).click()
  await expect(page.getByRole('alert')).toContainText('当前显示上次快照')
  await expect(failures).toContainText('network down')
  await expect(page.getByRole('link', { name: /任务总数/ })).toContainText(/任务总数\s*3/)
})

test('总览请求失败保留错误，重试成功才显示空快照', async ({ page }) => {
  // 等浏览器呈现加载态后才放行首次响应，避免依赖网络时延。
  let release!: () => void
  const pending = new Promise<void>((resolve) => {
    release = resolve
  })
  let recover = false
  await page.route('**/api/overview', async (route) => {
    await pending
    return recover
      ? route.fulfill({
          json: {
            ...OVERVIEW,
            channels: { total: 0, active: 0, paused: 0, retired: 0 },
            tasks: { total: 0, byStatus: {} },
            nodes: { total: 0, online: 0, offline: 0 },
            recentFailures: [],
          },
        })
      : route.fulfill({ status: 404, json: { error: 'not_found', message: '总览暂不可用' } })
  })
  await page.goto('/')
  await expect(page.getByRole('status')).toContainText('正在加载总览')
  await expect(page.getByRole('button', { name: '刷新' })).toBeDisabled()
  release()
  await expect(page.getByText('总览暂不可用')).toBeVisible()
  const channelTotal = page.getByRole('link', { name: /渠道总数/ })
  await expect(channelTotal).toContainText(/渠道总数\s*—\s*启用/)
  await expect(page.getByText('暂无失败任务')).toHaveCount(0)
  recover = true
  await page.getByRole('button', { name: '重试' }).click()
  await expect(page.getByText('暂无失败任务')).toBeVisible()
  await expect(channelTotal).toContainText(/渠道总数\s*0\s*启用/)
  await expect(page.getByRole('alert')).toHaveCount(0)
})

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

test('取消任务需要二次确认', async ({ page }) => {
  let cancelled = false
  await page.route(/\/api\/tasks(\?.*)?$/, (route) =>
    route.fulfill({
      status: 200,
      contentType: 'application/json',
      body: JSON.stringify(TASKS),
    }),
  )
  await page.route(/\/api\/tasks\/1\/cancel(\?.*)?$/, (route) => {
    cancelled = true
    return route.fulfill({ status: 204 })
  })

  await page.goto('/tasks')

  await expect(page.getByRole('heading', { name: '任务' })).toBeVisible()
  const details = page.getByRole('button', { name: '详情' })
  await details.click()
  await expect(page.getByRole('dialog')).toContainText('channel_id')
  await page.keyboard.press('Escape')
  await expect(details).toBeFocused()
  expect(cancelled).toBe(false)
  await page.getByRole('button', { name: '取消' }).click()
  await expect(page.getByRole('dialog', { name: '任务 #1' })).toBeVisible()
  await page.getByRole('button', { name: '确认取消' }).click()
  await expect.poll(() => cancelled).toBe(true)
})

test('任务拒绝失真列表与错配详情，重读后只允许操作原编号', async ({ page }) => {
  const writes: string[] = []
  const upper = '9007199254740991'
  let valid = false
  // 保留网络上的十进制原文，两个不同的 bigint 在浏览器解码后会重合。
  const row = (id: string) => JSON.stringify(TASKS.items[0]).replace('"id":1', '"id":' + id)
  await page.route('**/api/tasks**', (route) => {
    const request = route.request()
    const path = new URL(request.url()).pathname
    if (request.method() !== 'GET') {
      writes.push(path)
      return route.fulfill({ status: 204 })
    }
    const body =
      path === '/api/tasks'
        ? valid
          ? '{"items":[],"total":0,"page":1,"pageSize":20}'
          : '{"items":[' +
            row('9007199254740992') +
            ',' +
            row('9007199254740993') +
            '],"total":2,"page":1,"pageSize":20}'
        : row(valid ? upper : '8')
    return route.fulfill({ contentType: 'application/json', body })
  })
  await page.goto('/tasks')
  await expect(page.getByRole('alert')).toContainText('响应异常')
  await expect(page.getByRole('button', { name: '取消' })).toHaveCount(0)
  await page.goto('/tasks?task=' + upper)
  const dialog = page.getByRole('dialog')
  await expect(dialog.getByRole('alert')).toContainText('任务详情加载失败')
  await expect(dialog.getByRole('button', { name: '确认取消' })).toHaveCount(0)
  expect(writes).toEqual([])
  valid = true
  await dialog.getByRole('button', { name: '重试' }).click()
  await dialog.getByRole('button', { name: '确认取消' }).click()
  await expect.poll(() => writes).toEqual(['/api/tasks/' + upper + '/cancel'])
})

test('节点页展示节点状态', async ({ page }) => {
  // 当前连接数为零时仍应显示持久镜像，离线测试不向本机管理端请求目录。
  await page.route('**/api/crawler-adapters/catalog', (route) =>
    route.fulfill({
      json: { onlineCount: 0, reportedCount: 0, nodeLoads: [], executionNodes: [], items: [] },
    }),
  )
  await page.route('**/api/nodes', (route) =>
    route.fulfill({
      status: 200,
      contentType: 'application/json',
      body: JSON.stringify([
        {
          nodeId: '11111111-1111-1111-1111-111111111111',
          nodeType: 'crawler',
          status: 'online',
          deviceJson: '{"host":"node-1"}',
          extraJson: '{}',
          createTime: '2026-11-10T10:00:00Z',
          updateTime: '2026-11-10T11:00:00Z',
        },
      ]),
    }),
  )

  await page.goto('/nodes')

  await expect(page.getByText('暂无在线采集节点', { exact: true })).toBeVisible()
  await expect(page.getByRole('heading', { name: '节点' })).toBeVisible()
  await expect(page.getByText('在线', { exact: true })).toBeVisible()
})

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
