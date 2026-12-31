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
