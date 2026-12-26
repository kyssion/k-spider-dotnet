import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { fireEvent, render, screen, waitFor } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { afterEach, expect, it, vi } from 'vitest'
import * as api from '../../api/endpoints/operations'
import { TrendPanel } from './TrendPanel'
import { structuredTarget } from './diagnostics'

afterEach(() => vi.restoreAllMocks())

/** 每个用例使用全新的查询缓存，显式验证空窗与重试。 */
function show() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  render(
    <QueryClientProvider client={client}>
      <TrendPanel />
    </QueryClientProvider>,
  )
}

it('只有结构化关联可跳转，损坏的编号与陌生渠道不使用文案兜底', () => {
  const known = new Set([7])
  const alert: api.MonitorAlert = {
    key: 'conflict:7',
    code: 'conflict',
    severity: 'critical',
    message: '任务 #44 已改名',
    channelId: 7,
    taskIds: [5, 8],
  }
  expect(structuredTarget(alert, known)).toMatchObject({
    id: 7,
    conflicts: [5, 8],
    task: undefined,
  })
  expect(
    structuredTarget({ ...alert, taskIds: [5, Number.MAX_SAFE_INTEGER + 1] }, known).conflicts,
  ).toEqual([])
  expect(structuredTarget({ ...alert, channelId: 1, sourceId: 3, jobId: -1 }, known)).toEqual({
    id: undefined,
    task: undefined,
    conflicts: [],
    job: undefined,
    source: undefined,
  })
})

it('切换指标复用同一份样本，选择缺测和未知均不能读成零', async () => {
  const user = userEvent.setup()
  const point: api.MonitorPoint = {
    bucket: '2026-12-25T01:00:00Z',
    sampledAt: '2026-12-25T01:01:00Z',
    alerts: 0,
    pending: null,
    failedArticles: 1,
    queuedJobs: 2,
    runningTasks: 2,
    onlineNodes: 1,
  }
  const load = vi
    .spyOn(api, 'getTrends')
    .mockResolvedValueOnce([
      point,
      { ...point, bucket: '2026-12-25T01:05:00Z', sampledAt: null, alerts: null },
      {
        ...point,
        bucket: '2026-12-25T01:10:00Z',
        sampledAt: '2026-12-25T01:10:20Z',
        alerts: 3,
        pending: 0,
      },
    ])
    .mockResolvedValueOnce([])
  show()
  expect(load).not.toHaveBeenCalled()
  await user.click(screen.getByText('历史趋势'))
  const slider = await screen.findByRole('slider')
  expect(slider).toHaveAttribute('aria-valuetext', expect.stringMatching(/ · 3$/))
  expect(screen.getByText(/样本峰值 3/)).toHaveTextContent('有效读数 2 / 3')
  fireEvent.change(slider, { target: { value: '1' } })
  expect(slider).toHaveAttribute('aria-valuetext', expect.stringContaining('缺测'))
  fireEvent.change(slider, { target: { value: '0' } })
  expect(slider).toHaveAttribute('aria-valuetext', expect.stringMatching(/ · 0$/))
  await user.selectOptions(screen.getByLabelText('趋势指标'), 'pending')
  expect(slider).toHaveAttribute('aria-valuetext', expect.stringContaining('未知'))
  expect(load).toHaveBeenCalledTimes(1)
  await user.selectOptions(screen.getByLabelText('趋势窗口'), '7d')
  expect(await screen.findByText(/暂无巡检样本/)).toBeVisible()
  expect(screen.queryByRole('slider')).toBeNull()
  expect(load.mock.calls).toEqual([['24h'], ['7d']])
})

it('加载失败单独重试，收起后退出历史查询', async () => {
  const user = userEvent.setup()
  let fail!: (error: Error) => void
  const pending = new Promise<api.MonitorPoint[]>((_, reject) => {
    fail = reject
  })
  vi.spyOn(api, 'getTrends').mockReturnValueOnce(pending).mockResolvedValueOnce([])
  show()
  await user.click(screen.getByText('历史趋势'))
  await screen.findByText('加载中…')
  fail(new Error('趋势不可用'))
  expect(await screen.findByRole('alert')).toHaveTextContent('趋势不可用')
  await user.click(screen.getByRole('button', { name: '重试' }))
  await screen.findByText(/暂无巡检样本/)
  await user.click(screen.getByText('历史趋势'))
  await waitFor(() => expect(screen.queryByLabelText('趋势指标')).toBeNull())
})
