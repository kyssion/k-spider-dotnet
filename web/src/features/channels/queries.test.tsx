import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { renderHook, waitFor } from '@testing-library/react'
import type { ReactNode } from 'react'
import { expect, it, vi } from 'vitest'
import * as api from '../../api/endpoints/channels'
import { useChannels } from './queries'

it('仅同一筛选下翻页可保留旧数据，切换分类或状态时不能展示旧渠道操作', async () => {
  const client = new QueryClient()
  const wrapper = ({ children }: { children: ReactNode }) => (
    <QueryClientProvider client={client}>{children}</QueryClientProvider>
  )
  const initial = { categoryId: 1, status: 'active', page: 1, pageSize: 20 }
  // 只放行首页，让断言始终发生在下一次查询尚未完成时。
  const page = { items: [], page: 1, pageSize: 20, total: 25 }
  const list = vi
    .spyOn(api, 'listChannels')
    .mockResolvedValueOnce(page)
    .mockImplementation(() => new Promise(() => {}))
  try {
    const { result, rerender, unmount } = renderHook(useChannels, {
      initialProps: initial,
      wrapper,
    })
    await waitFor(() => expect(result.current.isSuccess).toBe(true))
    rerender({ ...initial, page: 2 })
    expect(result.current.isPlaceholderData).toBe(true)
    expect(result.current.data).toEqual(page)
    rerender({ ...initial, categoryId: 2 })
    expect(result.current.data).toBeUndefined()
    rerender({ ...initial, status: 'paused' })
    expect(result.current.data).toBeUndefined()
    rerender({ ...initial, pageSize: 50 })
    expect(result.current.data).toBeUndefined()
    unmount()
  } finally {
    list.mockRestore()
    client.clear()
  }
})
