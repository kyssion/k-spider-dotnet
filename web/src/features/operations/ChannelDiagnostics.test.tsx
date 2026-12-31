import { render, screen, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { MemoryRouter } from 'react-router-dom'
import { expect, it } from 'vitest'
import { ChannelDiagnostics } from './ChannelDiagnostics'
import { alertTarget, channelPage } from './diagnostics'
import type { ChannelHealth } from '../../api/endpoints/operations'
import { diagnosisPath, taskChannel } from '../../lib/diagnostics'

/** 诊断字段独立变化，未上报的执行信息不补成成功或失败。 */
function sample(id: number, extra: Partial<ChannelHealth> = {}): ChannelHealth {
  return {
    channelId: id,
    name: 'Feed ' + id,
    lastSourceAt: null,
    lastAttemptAt: null,
    lastSuccessAt: null,
    lastSuccessfulRoundAt: null,
    lastAddedAt: null,
    inactiveTaskId: null,
    abandonedTaskId: null,
    retentionDays: null,
    expiredSources: 0,
    affectedDetails: 0,
    affectedArticles: 0,
    stale: false,
    repeatedFailure: false,
    pendingDetails: 0,
    blockedDetails: 0,
    noNewData: false,
    reportTaskId: null,
    completedPages: null,
    failedPage: null,
    listComplete: null,
    discovered: 0,
    uniqueLinks: 0,
    listed: 0,
    unlisted: 0,
    scanCapped: false,
    discoveryLimitStreak: 0,
    oldestPendingAt: null,
    added: 0,
    updated: 0,
    ...extra,
  }
}

it('告警仅接受当前快照的渠道与完整冲突列表，未知日志保持原文', () => {
  const known = new Set([2])
  const conflict = '渠道 2 在途任务冲突 #19、#85，请核对后取消多余任务'
  expect(alertTarget(conflict, known)).toEqual({ id: 2, task: undefined, conflicts: [19, 85] })
  expect(alertTarget(conflict.replace('#85', '#9007199254740993'), known).conflicts).toEqual([])
  expect(alertTarget(conflict, new Set()).id).toBeUndefined()
  expect(alertTarget('日志 渠道 2 任务 #123', known).id).toBeUndefined()
  expect(alertTarget('任务 #123 状态错误', known).task).toBe(123)
  expect(alertTarget('任务 #12/3 状态错误', known).task).toBeUndefined()
})

it('待核对按渠道计数，普通待办和保留预览独立，异常计数缺失时不推断', () => {
  const channels = [
    sample(1, { pendingDetails: 1, retryingDetails: 1 }),
    sample(2, { expiredSources: 1 }),
    sample(3, { latestTaskStatus: 'push_failed' }),
    sample(4, { invalidFailureCountDetails: 1 }),
    sample(5),
    sample(6, { blockedDetails: 1, isolatedDetails: 2 }),
    sample(7, { repeatedFailure: true }),
  ]
  const rows = (scope: string) =>
    channelPage(channels, new URLSearchParams({ scope }), new Set([5, 7])).items.map(
      (c) => c.channelId,
    )
  expect(rows('attention')).toEqual([3, 4, 5, 6, 7])
  expect(rows('pending')).toEqual([1])
  expect(rows('expired')).toEqual([2])
})

it('名称筛选先于分页，刷新后收缩到实际末页，编号不会匹配同前缀', () => {
  const channels = Array.from({ length: 22 }, (_, i) => sample(i + 1))
  const params = new URLSearchParams('channel=feED+1&channelPage=3&page=7')
  expect(channelPage(channels, params, new Set())).toMatchObject({
    page: 2,
    total: 11,
    items: [sample(19)],
  })
  params.set('channel', '#1')
  expect(channelPage(channels, params, new Set())).toMatchObject({
    page: 1,
    total: 1,
    items: [sample(1)],
  })
  expect(diagnosisPath(2, params)).toBe('/operations?channel=%232&page=7#diagnostics')
  expect(params.get('channel')).toBe('#1')
})

it('损坏的任务包、无效类型和过大编号不产生渠道入口', () => {
  expect(taskChannel('{"channel_id":6}')).toBe(6)
  for (const text of [
    'null',
    '{',
    '{"channel_id":"6"}',
    '{"channel_id":-6}',
    '{"channel_id":9007199254740993}',
  ]) {
    expect(taskChannel(text)).toBeUndefined()
  }
})

it('任务有结果但没有产出报告时，不把缺失的报告显示为零产出', () => {
  render(
    <MemoryRouter>
      <ChannelDiagnostics
        channels={[sample(1, { latestTaskId: 7, latestTaskStatus: 'running' })]}
        alerted={new Set()}
      />
    </MemoryRouter>,
  )
  expect(screen.getByRole('link', { name: '任务 #7' })).toHaveAttribute('href', '/tasks?task=7')
  const table = within(screen.getByRole('table', { name: '保留期预览' }))
  const index = table
    .getAllByRole('columnheader')
    .indexOf(table.getByRole('columnheader', { name: '最近采集产出' }))
  expect(table.getAllByRole('cell')[index]).toHaveTextContent('—')
  expect(screen.queryByText(/发现 0/)).not.toBeInTheDocument()
})

it('最新任务和旧报告分别定位，停止原因优先于历史完成标记', () => {
  render(
    <MemoryRouter>
      <ChannelDiagnostics
        channels={[
          sample(1, {
            latestTaskId: 9,
            reportTaskId: 8,
            completedPages: 2,
            listComplete: true,
            listStopReason: 'unknown',
          }),
        ]}
        alerted={new Set()}
      />
    </MemoryRouter>,
  )
  for (const id of [9, 8]) {
    expect(screen.getByRole('link', { name: '任务 #' + id })).toHaveAttribute(
      'href',
      '/tasks?task=' + id,
    )
  }
  expect(screen.getByText(/本次已完成 2 页/)).toHaveTextContent('写入结果待核对')
  expect(screen.queryByText(/列表完成/)).not.toBeInTheDocument()
})

it('渠道列表提供复核链接、空态和重置，未提供编号时保留异常数量', async () => {
  const user = userEvent.setup()
  render(
    <MemoryRouter>
      <ChannelDiagnostics
        channels={[
          sample(6, {
            invalidRetryDetails: 2,
            invalidFailureCountDetails: 1,
            invalidFailureCountSourceId: 11,
          }),
        ]}
        alerted={new Set()}
      />
    </MemoryRouter>,
  )
  expect(screen.getByText('重试时间异常 2 条')).toBeInTheDocument()
  expect(screen.getByRole('link', { name: '失败计数异常 1 条 · 资源 #11' })).toHaveAttribute(
    'href',
    '/raw-data/sources/11?channelId=6',
  )
  await user.type(screen.getByLabelText('渠道名称或 #编号'), '#7')
  await user.click(screen.getByRole('button', { name: '筛选渠道' }))
  expect(screen.getByText('没有匹配的渠道')).toBeInTheDocument()
  await user.click(screen.getByRole('button', { name: '清空渠道条件' }))
  expect(screen.getByRole('link', { name: 'Feed 6 #6' })).toBeInTheDocument()
})
