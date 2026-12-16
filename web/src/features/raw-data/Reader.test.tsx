import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { render, screen } from '@testing-library/react'
import { MemoryRouter } from 'react-router-dom'
import userEvent from '@testing-library/user-event'
import { afterEach, expect, it, vi } from 'vitest'
import * as api from '../../api/endpoints/raw-data'
import { Reader } from './Reader'

const source = {
  id: 3,
  channelId: 5,
  channelName: '快讯',
  detailCount: 0,
  recordKey: 'abc',
  adapter: 'feed',
  execStatus: 'success',
  dataStatus: 'normal',
  rawSize: 5,
  rawEncoding: 'base64' as const,
  rawBase64: btoa('hello'),
  createTime: '2026-12-10T01:00:00Z',
  updateTime: '2026-12-11T01:00:00Z',
}

/** 按真实路由与查询生命周期挂载，避免测试绕过读取错误边界。 */
function openReader() {
  render(
    <MemoryRouter>
      <QueryClientProvider
        client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}
      >
        <Reader sourceId={3} back="/raw-data" />
      </QueryClientProvider>
    </MemoryRouter>,
  )
}

afterEach(() => vi.restoreAllMocks())

it('无详情时可以重试并查看资源原文', async () => {
  vi.spyOn(api, 'listDetails').mockResolvedValue({ items: [], page: 1, pageSize: 20, total: 0 })
  vi.spyOn(api, 'readRaw').mockRejectedValueOnce(new Error('读取失败')).mockResolvedValue(source)
  openReader()
  expect(await screen.findByText(/暂无关联详情/)).toBeVisible()
  expect(await screen.findByRole('alert')).toHaveTextContent('读取失败')
  await userEvent.setup().click(screen.getByText('重试'))
  expect(await screen.findByText('hello')).toBeVisible()
})

it('拒绝展示错归到其他资源的详情', async () => {
  const item = { ...source, id: 6, fetchUrl: 'https://example.test', sourceId: 3 }
  vi.spyOn(api, 'listDetails').mockResolvedValue({ items: [item], total: 1, pageSize: 20, page: 1 })
  vi.spyOn(api, 'readRaw')
    .mockResolvedValueOnce(source)
    .mockResolvedValue({ ...item, sourceId: 9, rawBase64: btoa('wrong') })
  openReader()
  expect(await screen.findByText('hello')).toBeVisible()
  await userEvent.setup().selectOptions(screen.getByLabelText(/阅读内容/), '6')
  expect(await screen.findByRole('alert')).toHaveTextContent('记录与当前资源不匹配')
  expect(screen.queryByText('wrong')).toBeNull()
  expect(screen.queryByText('hello')).toBeNull()
})

it('超长原文可往返阅读并保留 HTML 字面量', async () => {
  const raw = 'a'.repeat(64 * 1024) + '<img src="end">'
  vi.spyOn(api, 'listDetails').mockResolvedValue({ items: [], page: 1, pageSize: 20, total: 0 })
  vi.spyOn(api, 'readRaw').mockResolvedValue({
    ...source,
    rawBase64: btoa(raw),
    rawSize: raw.length,
  })
  const user = userEvent.setup()
  openReader()
  expect(await screen.findByText('上一段')).toBeDisabled()
  await user.click(screen.getByText('下一段'))
  expect(screen.getByText('<img src="end">')).toBeVisible()
  expect(screen.getByText('下一段')).toBeDisabled()
  await user.click(screen.getByText('上一段'))
  expect(screen.queryByText('<img src="end">')).toBeNull()
  expect(screen.getByText('第 1 / 2 段')).toBeVisible()
})
