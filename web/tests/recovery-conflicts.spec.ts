import { expect, test } from '@playwright/test'
import { metrics, updatedAt } from './fixtures/operations'

// 同一个作业可以在恢复后再次暂停。旧窗口不能凭相同的编号继续确认新游标。
const paused = {
  kind: 'replay',
  id: 19,
  status: 'paused',
  fromId: 5,
  toId: 18,
  lastId: 8,
  succeeded: 4,
  failed: 0,
  skipped: 0,
  updatedAt,
}

// 用第二行的编号确认新响应已渲染。目标作业移到另一行时，只要版本不变仍可确认。
for (const change of [
  '未变化',
  '推进游标',
  '再次暂停',
  '变更区间',
  '已排队',
  '移出列表',
  '读取失败',
  '自动重试',
]) {
  test(`重放确认遇到轮询${change}时核对原作业`, async ({ page }) => {
    await page.clock.install()
    let reads = 0
    const writes: string[] = []
    const original = { ...paused, updatedAt: '2026-12-23T09:00:00.000001Z' }
    await page.route('**/api/operations', (r) => r.fulfill({ json: metrics }))
    await page.route('**/api/article-jobs/history?**', (r) => {
      const second = ++reads === 2
      const job = { ...original }
      if (second) {
        if (change === '读取失败') return r.fulfill({ status: 400, json: { error: 'read_failed' } })
        if (change === '自动重试') return r.fulfill({ status: 503, json: { error: 'unavailable' } })
        if (change === '推进游标') job.lastId = 12
        if (change === '再次暂停') job.updatedAt = '2026-12-23T09:00:00.000002Z'
        if (change === '变更区间') job.toId = 21
        if (change === '已排队') job.status = 'queued'
      }
      const marker = { ...paused, id: 30 + reads, kind: 'incremental', status: 'completed' }
      const items = writes.length || (second && change === '移出列表') ? [marker] : [job, marker]
      if (second) items.reverse()
      return r.fulfill({ json: { items, page: 1, pageSize: 10, total: items.length } })
    })
    await page.route('**/api/article-jobs/*/resume', (r) => {
      writes.push(r.request().method() + ' ' + new URL(r.request().url()).pathname)
      return r.fulfill({ status: 204 })
    })
    await page.goto('/operations')
    const open = page.getByRole('button', { name: '恢复暂停作业' })
    const dialog = page.getByRole('dialog', { name: '恢复重放' })
    const confirm = dialog.getByRole('button', { name: '确认恢复' })
    await open.click()
    await expect(dialog).toContainText('从详情 #9 继续')
    await page.clock.fastForward(11000)
    const panel = page.locator('#jobs')
    if (change !== '自动重试') {
      await expect(panel).toContainText(change === '读取失败' ? 'read_failed' : '增量 #32')
    }
    if (change !== '未变化') {
      await expect(confirm).toBeDisabled()
      await expect(dialog.getByRole('alert')).toContainText('重新核对')
      await expect(dialog).not.toContainText('从详情 #13 继续')
      if (change !== '推进游标') {
        // 后续轮询即使又出现原快照，也不能使已失效的授权复活。
        await page.clock.fastForward(11000)
        await expect(panel).toContainText('增量 #33')
        await expect(confirm).toBeDisabled()
      }
      await page.keyboard.press('Escape')
      await open.click()
      await expect(dialog).toContainText(
        change === '推进游标' ? '从详情 #13 继续' : '从详情 #9 继续',
      )
    }
    expect(writes).toEqual([])
    await confirm.click()
    await expect(dialog).toHaveCount(0)
    expect(writes).toEqual(['POST /api/article-jobs/19/resume'])
  })
}

test('重放区间或游标无法精确表示时仅阻止异常行恢复，保留同页合法作业', async ({ page }) => {
  const writes: string[] = []
  await page.route('**/api/operations', (r) => r.fulfill({ json: metrics }))
  await page.route('**/api/article-jobs/history?**', (r) => {
    // 直接构造 HTTP 字节。若先转成 JS 数字，9007199254740993 在返回浏览器前就会被舍入。
    const raw = [
      '{"id":1,"fromId":9007199254740993,"toId":9007199254740993,"lastId":0',
      '{"id":2,"fromId":1,"toId":9007199254740993,"lastId":8',
      '{"id":3,"fromId":1,"toId":18,"lastId":9007199254740993',
      '{"id":4,"fromId":1,"toId":9007199254740991,"lastId":9007199254740991',
      '{"id":5,"fromId":9007199254740991,"toId":9007199254740991,"lastId":0',
      '{"id":6,"fromId":1,"toId":9007199254740991,"lastId":9007199254740990',
    ].map(
      (prefix) => prefix + ',"kind":"replay","status":"paused","updatedAt":"' + updatedAt + '"}',
    )
    const incremental = { ...paused, id: 7, kind: 'incremental', status: 'completed', lastId: 10 }
    const items = [...raw, JSON.stringify(incremental), JSON.stringify(paused)]
    return r.fulfill({
      contentType: 'application/json',
      body: '{"items":[' + items.join(',') + '],"page":1,"pageSize":10,"total":8}',
    })
  })
  await page.route('**/api/article-jobs/*/resume', (r) => {
    writes.push(r.request().method() + ' ' + new URL(r.request().url()).pathname)
    return r.fulfill({ status: 204 })
  })
  await page.goto('/operations')
  const table = page.getByRole('table', { name: '加工作业' })
  await expect(table).toContainText('增量 #7')
  await expect(table).not.toContainText('9007199254740992')
  const row = (id: number) => table.getByRole('row').filter({ hasText: '重放 #' + id + ' ·' })
  for (const id of [1, 2, 3, 4]) {
    await expect(row(id)).toContainText('编号无法核对')
    await expect(row(id).getByRole('button')).toHaveCount(0)
  }
  await expect(table.getByRole('button', { name: '恢复暂停作业' })).toHaveCount(3)
  const dialog = page.getByRole('dialog')
  for (const id of [5, 6]) {
    await row(id).getByRole('button').click()
    await expect(dialog).toContainText('从详情 #9007199254740991 继续')
    await page.keyboard.press('Escape')
  }
  expect(writes).toEqual([])
  await row(19).getByRole('button').click()
  await expect(dialog).toContainText('从详情 #9 继续')
  await dialog.getByRole('button', { name: '确认恢复' }).click()
  await expect(dialog).toHaveCount(0)
  expect(writes).toEqual(['POST /api/article-jobs/19/resume'])
})

for (const failure of ['冲突', '已删除', '回执中断']) {
  test(`重放恢复${failure}后原确认失效，核对新游标才可再次提交`, async ({ page }) => {
    const writes: string[] = []
    await page.route('**/api/operations', (r) => r.fulfill({ json: metrics }))
    await page.route('**/api/article-jobs/history?**', (r) => {
      const items =
        writes.length === 0
          ? [paused]
          : failure === '已删除' || writes.length === 2
            ? []
            : [{ ...paused, lastId: 12 }]
      return r.fulfill({ json: { items, page: 1, pageSize: 10, total: items.length } })
    })
    await page.route('**/api/article-jobs/*/resume', (r) => {
      writes.push(r.request().method() + ' ' + new URL(r.request().url()).pathname)
      if (writes.length === 2) return r.fulfill({ status: 204 })
      if (failure === '回执中断') return r.abort()
      return r.fulfill({ status: failure === '已删除' ? 404 : 409, json: { error: 'changed' } })
    })
    await page.goto('/operations?status=paused')
    const open = page.getByRole('button', { name: '恢复暂停作业' })
    const dialog = page.getByRole('dialog')
    const confirm = dialog.getByRole('button', { name: '确认恢复' })
    await open.click()
    await expect(dialog).toContainText('从详情 #9 继续')
    await confirm.click()
    await expect(dialog.getByRole('alert')).toBeVisible()
    // 重读可能同时丢失原作业，应保留写失败的实际原因。
    if (failure !== '回执中断') {
      await expect(dialog.getByRole('alert')).toContainText(
        failure === '冲突' ? '状态已变化' : 'changed',
      )
    }
    await expect(confirm).toBeDisabled()
    await page.keyboard.press('Escape')
    expect(writes).toEqual(['POST /api/article-jobs/19/resume'])
    if (failure !== '已删除') {
      await open.click()
      await expect(dialog).toContainText('从详情 #13 继续')
      await confirm.click()
      await expect(dialog).toHaveCount(0)
      expect(writes).toEqual(Array(2).fill('POST /api/article-jobs/19/resume'))
    }
    await expect(open).toHaveCount(0)
  })
}

for (const detail of [true, false]) {
  const label = detail ? '详情' : '增量'
  test(`${label}隔离恢复冲突且重读失败，仅允许重试查询并重新核对新编号`, async ({ page }) => {
    const kind = detail ? 'detail' : 'article'
    const writes: string[] = []
    let unavailable = true
    await page.route('**/api/operations', (r) =>
      r.fulfill({
        json: { ...metrics, [detail ? 'detailFaults' : 'incrementalFaults']: 1 },
      }),
    )
    await page.route('**/api/article-jobs/history?**', (r) =>
      r.fulfill({ json: { items: [], total: 0, page: 1, pageSize: 10 } }),
    )
    await page.route('**/api/' + kind + '-faults**', (r) => {
      const request = r.request()
      if (request.method() !== 'GET') {
        writes.push(request.method() + ' ' + new URL(request.url()).pathname)
        return writes.length === 1
          ? r.fulfill({ status: 409, json: { error: 'conflict', message: '隔离记录已变化' } })
          : r.fulfill({ status: 204 })
      }
      if (writes.length && unavailable)
        return r.fulfill({ status: 400, json: { error: 'read_failed' } })
      const row = {
        id: writes.length ? 12 : 8,
        channelId: 2,
        attempts: 5,
        lastError: '拒写',
        ...(detail ? { sourceId: 42, updatedAt } : { detailId: 42, inputTime: updatedAt }),
      }
      return r.fulfill({ json: writes.length === 2 ? [] : [row] })
    })
    await page.goto('/operations')
    const dialog = page.getByRole('dialog')
    const confirm = dialog.getByRole('button', { name: '确认恢复' + label })
    await page.getByRole('button', { name: '恢复' + label + ' #8' }).click()
    await confirm.click()
    await expect(dialog).toContainText('隔离记录已变化')
    await expect(confirm).toBeDisabled()
    await page.keyboard.press('Escape')
    await expect(page.getByText('read_failed')).toBeVisible()
    unavailable = false
    await page.getByRole('button', { name: '重试', exact: true }).click()
    await page.getByRole('button', { name: '恢复' + label + ' #12' }).click()
    expect(writes).toEqual(['POST /api/' + kind + '-faults/8/resume'])
    await confirm.click()
    await expect(dialog).toHaveCount(0)
    expect(writes).toEqual([8, 12].map((id) => 'POST /api/' + kind + '-faults/' + id + '/resume'))
  })
}

test('回退到未筛选作业时关闭旧恢复确认，前进不会恢复旧授权', async ({ page }) => {
  let writes = 0
  await page.route('**/api/operations', (r) => r.fulfill({ json: metrics }))
  await page.route('**/api/article-jobs/history?**', (r) => {
    const items = new URL(r.request().url()).searchParams.has('id') ? [paused] : []
    return r.fulfill({ json: { items, total: items.length, page: 1, pageSize: 10 } })
  })
  await page.route('**/api/article-jobs/*/resume', (r) => {
    writes++
    return r.fulfill({ status: 204 })
  })
  await page.goto('/operations')
  await page.getByLabel('作业编号').fill('19')
  await page.getByRole('button', { name: '筛选作业' }).click()
  await page.getByRole('button', { name: '恢复暂停作业' }).click()
  await expect(page.getByRole('dialog')).toBeVisible()
  await page.goBack()
  await expect(page.getByRole('dialog')).toHaveCount(0)
  await page.goForward()
  await expect(page.getByRole('button', { name: '恢复暂停作业' })).toBeVisible()
  await expect(page.getByRole('dialog')).toHaveCount(0)
  expect(writes).toBe(0)
})
