import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { render, screen } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { afterEach, expect, it, vi } from 'vitest'
import { TaskHostReview } from './TaskHostReview'
import * as monitoring from '../../api/endpoints/monitoring'
import type { HostWait, Operations } from '../../api/endpoints/operations'
import { queryKeys } from '../../lib/query-keys'

// 模拟未来编辑器改用另一入口。历史 v1 任务必须与当时的采集端约定一致。
vi.mock('../channels/crawl', () => ({
  statsPreset: { list_url: 'https://new.example/list' },
}))

afterEach(() => vi.restoreAllMocks())

/** 测试只提供等待明细，不依赖无关的作业与产出指标。 */
function show(json: string) {
  const client = new QueryClient()
  client.setQueryData(queryKeys.operations, { hostWaits: [] })
  render(
    <QueryClientProvider client={client}>
      <TaskHostReview json={json} />
    </QueryClientProvider>,
  )
}

it('仅主动核对冻结主机，不复用先前结论，不把超时许可当成冷却', async () => {
  const user = userEvent.setup()
  const load = vi.spyOn(monitoring, 'getOperations')
  const response = (hostWaits?: Partial<HostWait>[]) => ({ hostWaits }) as Operations
  load
    .mockResolvedValueOnce(
      response([
        { host: 'other.example', reviewId: 'other' },
        { host: 'a.example', cooldownUntil: '2026-12-26T01:00:00Z', reason: '来源限流' },
      ]),
    )
    .mockResolvedValueOnce(
      response([{ host: 'a.example', reviewId: 'held', cooldownUntil: '2026-12-20T00:00:00Z' }]),
    )
    .mockRejectedValueOnce(new Error('unavailable'))
    .mockResolvedValueOnce(response())
    .mockResolvedValueOnce(response([]))
  show('{"execution":{"version":1,"crawl":{"list_url":"https://A.example/list?q=hidden"}}}')
  expect(screen.getByText(/快照列表主机/)).toHaveTextContent('a.example')
  expect(screen.queryByText(/hidden/)).toBeNull()
  expect(screen.queryByRole('status')).toBeNull()
  expect(load).not.toHaveBeenCalled()
  for (const label of [
    '来源限流',
    '许可释放待核对',
    '核对失败',
    '未提供主机等待明细',
    '本次未报告该主机等待',
  ]) {
    await user.click(screen.getByRole('button', { name: '核对主机等待' }))
    expect(await screen.findByRole('status')).toHaveTextContent(label)
  }
  expect(load).toHaveBeenCalledTimes(5)
})

it('内置统计局任务按固定入口显示', () => {
  show('{"execution":{"version":1,"source_adapter":"stats.zxfb.list"}}')
  expect(screen.getByText(/快照列表主机/)).toHaveTextContent('www.stats.gov.cn')
})

it('显式空规则仍使用历史入口，不能读取新预设', () => {
  show('{"execution":{"version":1,"source_adapter":"stats.zxfb.list","crawl":null}}')
  expect(screen.getByText(/快照列表主机/)).toHaveTextContent('www.stats.gov.cn')
})

it('有规则时按已保存的列表入口核对，不读取详情主机或新版预设', () => {
  show(
    '{"execution":{"version":1,"source_adapter":"stats.zxfb.list","crawl":{"list_url":"https://old.example/page","detail_host":"detail.example"}}}',
  )
  expect(screen.getByText(/快照列表主机/)).toHaveTextContent('old.example')
})

it.each([
  '{',
  '{}',
  '{"execution":{"version":2}}',
  '{"execution":{"version":2,"source_adapter":"stats.zxfb.list"}}',
  '{"execution":{"version":1,"source_adapter":"stats.zxfb.list","crawl":{}}}',
  '{"execution":{"version":1,"source_adapter":"stats.zxfb.list","crawl":{"list_url":"http://www.stats.gov.cn/"}}}',
  '{"execution":{"version":1,"crawl":{"list_url":"https://u@a.example/"}}}',
])('无法确认来源时隐藏核对入口 %s', (json) => {
  show(json)
  expect(screen.queryByRole('button')).toBeNull()
})
