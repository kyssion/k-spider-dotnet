import { render, screen } from '@testing-library/react'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { MemoryRouter } from 'react-router-dom'
import { afterEach, expect, it, vi } from 'vitest'
import * as api from '../api/endpoints/channels'
import { AdapterCatalogPage } from './AdapterCatalogPage'

afterEach(() => vi.restoreAllMocks())

/** 零在线与旧版节点都不能直接判为不支持。 */
it.each([
  { online: 0, reported: 0, nodes: [], expected: '无在线节点' },
  { online: 2, reported: 1, nodes: [], expected: '能力未确认' },
  { online: 2, reported: 2, nodes: [], expected: '暂无节点支持' },
  { online: 2, reported: 1, nodes: ['id'], expected: '1 个节点支持' },
])(
  '在线 $online 上报 $reported 时显示 $expected',
  async ({ online, reported, nodes, expected }) => {
    vi.spyOn(api, 'getAdapterCatalog').mockResolvedValue({
      onlineCount: online,
      reportedCount: reported,
      items: [
        {
          name: '新闻',
          code: 'feed',
          type: 'source',
          parserCode: 'news',
          updateTime: '2026-12-10T23:00:00Z',
          channels: [],
          supportingNodeIds: nodes,
        },
      ],
    })
    render(
      <MemoryRouter>
        <QueryClientProvider client={new QueryClient()}>
          <AdapterCatalogPage />
        </QueryClientProvider>
      </MemoryRouter>,
    )
    expect(await screen.findByText(expected)).toBeInTheDocument()
  },
)
