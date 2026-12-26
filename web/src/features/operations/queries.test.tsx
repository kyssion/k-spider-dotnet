import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { renderHook, waitFor } from '@testing-library/react'
import type { ReactNode } from 'react'
import { expect, it, vi } from 'vitest'
import { useArticles } from './queries'

it('共用搜索仅在最后一个读者切换或离开时取消实际请求', async () => {
  const client = new QueryClient()
  const wrapper = ({ children }: { children: ReactNode }) => (
    <QueryClientProvider client={client}>{children}</QueryClientProvider>
  )
  const signals: AbortSignal[] = []
  // 挂起到真实的取消通知到达，避免用请求时间推断读者是否仍在等待。
  vi.stubGlobal(
    'fetch',
    (_url: string, init: RequestInit) =>
      new Promise<Response>((_, reject) => {
        const signal = init.signal!
        signals.push(signal)
        signal.addEventListener('abort', () => reject(signal.reason), { once: true })
      }),
  )
  try {
    const useSearch = (q: string) => useArticles({ q, page: 1, status: '' })
    const first = renderHook(useSearch, { initialProps: '市场', wrapper })
    const other = renderHook(useSearch, { initialProps: '市场', wrapper })
    await waitFor(() => expect(signals).toHaveLength(1))
    first.rerender('统计局')
    await waitFor(() => expect(signals).toHaveLength(2))
    expect(signals[0].aborted).toBe(false)
    other.unmount()
    expect(signals[0].aborted).toBe(true)
    expect(signals[1].aborted).toBe(false)
    first.unmount()
    expect(signals[1].aborted).toBe(true)
  } finally {
    client.clear()
    vi.unstubAllGlobals()
  }
})

it('一个读者离开后，剩余读者仍从同一次检索取得结果', async () => {
  const client = new QueryClient()
  const wrapper = ({ children }: { children: ReactNode }) => (
    <QueryClientProvider client={client}>{children}</QueryClientProvider>
  )
  // 手动放行响应，确保读者卸载时请求尚未完成。
  let finish!: (response: Response) => void
  const request = vi.fn(
    (_url: string, init: RequestInit) =>
      new Promise<Response>((resolve, reject) => {
        finish = resolve
        init.signal?.addEventListener('abort', () => reject(init.signal?.reason), { once: true })
      }),
  )
  vi.stubGlobal('fetch', request)
  try {
    const useSearch = () => useArticles({ q: '美光', page: 1, status: '' })
    const first = renderHook(useSearch, { wrapper })
    const remaining = renderHook(useSearch, { wrapper })
    await waitFor(() => expect(request).toHaveBeenCalledTimes(1))
    first.unmount()
    const page = { items: [{ id: 7, title: '美光' }], total: 1, page: 1, pageSize: 20 }
    finish(Response.json(page))
    await waitFor(() => expect(remaining.result.current.data).toEqual(page))
    expect(request).toHaveBeenCalledTimes(1)
    remaining.unmount()
  } finally {
    client.clear()
    vi.unstubAllGlobals()
  }
})
