import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { render, screen, waitFor } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { afterEach, expect, it, vi } from 'vitest'
import * as api from '../../api/endpoints/channels'
import { ConfigurationDialog, type Editor } from './ConfigurationDialog'

const category = { id: 1, parentId: null, path: 'news', name: '资讯', sortNo: 0, status: 'active' }
const channel = {
  id: 2,
  categoryId: 1,
  channelName: '快讯',
  sourceAdapter: 'old',
  detailAdapter: 'old-detail',
  status: 'active',
  scheduleJson: '{}',
  extraJson: '{"id":9223372036854775807}',
  writeMode: 'skip',
  retentionDays: null,
  createTime: '',
  updateTime: '',
}

/** 空目录用于区分新建和保留已有适配器两个场景。 */
function openEditor(editor: Editor) {
  vi.spyOn(api, 'listAdapters').mockResolvedValue([])
  const write = vi.spyOn(api, 'writeConfiguration').mockResolvedValue(undefined)
  const saved = vi.fn()
  render(
    <QueryClientProvider client={new QueryClient()}>
      <ConfigurationDialog
        editor={editor}
        categories={[category, { ...category, id: 2, parentId: 1, path: 'news/child' }]}
        selected={1}
        onClose={vi.fn()}
        onSaved={saved}
      />
    </QueryClientProvider>,
  )
  return { user: userEvent.setup(), write, saved }
}

afterEach(() => vi.restoreAllMocks())

it('禁止移动到自身和后代，不能提交包含斜杠的路径段', async () => {
  const { user, write } = openEditor({ kind: 'category', item: category })
  expect(screen.getAllByRole('option', { name: '顶级分类' })).toHaveLength(1)
  expect(screen.getByLabelText('上级分类').querySelectorAll('option')).toHaveLength(1)
  await user.type(screen.getByLabelText('分类名称'), '/test')
  await user.click(screen.getByText('保存'))
  expect(screen.getByRole('alert')).toHaveTextContent('不能包含 /')
  expect(write).not.toHaveBeenCalled()
})

it('空目录阻止新建渠道，说明缺少的配置', async () => {
  openEditor({ kind: 'channel' })
  expect(await screen.findByText(/尚无可用的列表适配器/)).toBeVisible()
  expect(screen.getByText('保存')).toBeDisabled()
})

it('历史渠道保留未登记编码与扩展参数，退役需要明确确认', async () => {
  const { user, write, saved } = openEditor({ kind: 'channel', item: channel })
  await user.selectOptions(await screen.findByLabelText('渠道状态'), 'retired')
  await user.click(screen.getByText('保存'))
  expect(write).not.toHaveBeenCalled()
  await user.click(screen.getByLabelText(/确认退役/))
  await user.click(screen.getByText('保存'))
  await waitFor(() => expect(saved).toHaveBeenCalledOnce())
  expect(write.mock.calls[0][0]).toMatchObject({
    id: 2,
    resource: 'channels',
    input: {
      sourceAdapter: 'old',
      detailAdapter: 'old-detail',
      extraJson: channel.extraJson,
      status: 'retired',
    },
  })
})

it('历史统计局渠道按需启用预设，勾选前不会写入规则', async () => {
  vi.spyOn(api, 'getAdapterCatalog').mockResolvedValue({
    onlineCount: 0,
    reportedCount: 0,
    items: [],
  })
  const { user, write, saved } = openEditor({
    kind: 'channel',
    item: { ...channel, sourceAdapter: 'stats.zxfb.list', detailAdapter: 'stats.zxfb.detail' },
  })
  await user.click(await screen.findByText('填入统计局预设'))
  expect(screen.getByLabelText('列表入口 URL')).toHaveValue('https://www.stats.gov.cn/sj/zxfb/')
  expect(screen.getByLabelText('列表条目选择器')).toHaveValue('div.list-content ul li')
  await user.click(screen.getByLabelText('自定义统计局采集规则'))
  await user.click(screen.getByText('保存'))
  await waitFor(() => expect(saved).toHaveBeenCalledOnce())
  expect(write.mock.calls[0][0]).toMatchObject({ input: { extraJson: channel.extraJson } })
})

it('编辑混合规则时回显原值并无损保留扩展字段', async () => {
  vi.spyOn(api, 'getAdapterCatalog').mockResolvedValue({
    onlineCount: 0,
    reportedCount: 0,
    items: [],
  })
  const crawl = {
    list_url: 'https://feed.example.org/list',
    item_path: '$.data',
    link_path: 'url',
    detail_path: '#body',
    batch_limit: 3,
  }
  const extraJson =
    '{"id":9223372036854775807,"crawl":' + JSON.stringify(crawl) + ',"other":[{"crawl":"x,}"}]}'
  const { user, write, saved } = openEditor({
    kind: 'channel',
    item: {
      ...channel,
      sourceAdapter: 'web.json.list',
      detailAdapter: 'web.html.detail',
      extraJson,
    },
  })
  expect(await screen.findByLabelText('列表数组路径')).toHaveValue('$.data')
  const limit = screen.getByLabelText('每轮批量上限')
  expect(limit).toHaveValue(3)
  await user.clear(limit)
  await user.type(limit, '5')
  await user.click(screen.getByText('保存'))
  await waitFor(() => expect(saved).toHaveBeenCalledOnce())
  const change = write.mock.calls[0][0]
  if (change.resource !== 'channels' || !change.input) throw new Error('缺少渠道写入')
  expect(change.input.extraJson).toContain('9223372036854775807')
  expect(JSON.parse(change.input.extraJson)).toMatchObject({
    crawl: { ...crawl, batch_limit: 5 },
    other: [{ crawl: 'x,}' }],
  })
})
