import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { render, screen, waitFor } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { afterEach, expect, it, vi } from 'vitest'
import * as api from '../../api/endpoints/channels'
import { ApiError } from '../../api/errors'
import { ConfigurationDialog } from './ConfigurationDialog'
import type { Editor } from './configuration'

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
function openEditor(editor: Editor, adapters: api.AdapterOption[] = []) {
  const catalog = vi.spyOn(api, 'listAdapters').mockResolvedValue(adapters)
  const write = vi.spyOn(api, 'writeConfiguration').mockResolvedValue(undefined)
  const saved = vi.fn()
  render(
    <QueryClientProvider
      client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}
    >
      <ConfigurationDialog
        editor={editor}
        categories={[category, { ...category, id: 2, parentId: 1, path: 'news/child' }]}
        selected={1}
        onClose={vi.fn()}
        onSaved={saved}
      />
    </QueryClientProvider>,
  )
  return { user: userEvent.setup(), write, saved, catalog }
}

afterEach(() => vi.restoreAllMocks())

/** 模拟能处理两种详情格式的目录，供手动切换和重复套用同一预设使用。 */
function openNewsEditor(item?: typeof channel) {
  vi.spyOn(api, 'getAdapterCatalog').mockResolvedValue({
    onlineCount: 0,
    reportedCount: 0,
    items: [],
  })
  return openEditor({ kind: 'channel', item }, [
    { code: 'web.json.list', name: 'JSON 列表', type: 'source' },
    { code: 'web.html.detail', name: 'HTML 详情', type: 'detail' },
    { code: 'web.json.detail', name: 'JSON 详情', type: 'detail' },
    { code: 'glh.live.list', name: '快讯列表', type: 'source' },
    { code: 'glh.live.detail', name: '快讯原文', type: 'detail' },
  ])
}

it('通用列表仅有异格式详情可选时，默认配对与规则提示都使用实际目录', async () => {
  vi.spyOn(api, 'getAdapterCatalog').mockResolvedValue({
    onlineCount: 0,
    reportedCount: 0,
    items: [],
  })
  const { user } = openEditor({ kind: 'channel' }, [
    { code: 'web.json.list', name: 'JSON 列表', type: 'source' },
    { code: 'web.html.detail', name: 'HTML 详情', type: 'detail' },
    { code: 'glh.live.list', name: '快讯列表', type: 'source' },
    { code: 'glh.live.detail', name: '快讯原文', type: 'detail' },
  ])
  const source = await screen.findByLabelText('列表适配器')
  expect(screen.getByLabelText('详情适配器')).toHaveValue('web.html.detail')
  expect(screen.queryByLabelText('详情正文选择器')).toBeInTheDocument()
  await user.selectOptions(source, 'glh.live.list')
  await user.selectOptions(source, 'web.json.list')
  expect(screen.getByLabelText('详情适配器')).toHaveValue('web.html.detail')
  expect(screen.getByLabelText('详情正文选择器')).toBeVisible()
})

it('重复套用同一预设重填规则，切换方案只重填预算并关闭试采调度', async () => {
  const { user, write, saved } = openNewsEditor()
  const preset = await screen.findByRole('button', { name: '新浪财经滚动' })
  await user.type(screen.getByLabelText('渠道名称'), '新渠道')
  await user.click(preset)
  await user.click(screen.getByLabelText('启用定时调度'))
  await user.type(screen.getByLabelText('调度间隔（秒）'), '360')
  await user.type(screen.getByLabelText('列表数组路径'), '.edited')
  await user.selectOptions(screen.getByLabelText('详情适配器'), 'web.json.detail')
  await user.click(screen.getByText('单条试采'))
  expect(screen.getByLabelText('启用定时调度')).not.toBeChecked()
  expect(screen.getByLabelText('每轮批量上限')).toHaveValue(1)
  expect(screen.getByLabelText('列表数组路径')).toHaveValue('$.result.data.edited')
  expect(screen.getByLabelText('详情适配器')).toHaveValue('web.json.detail')
  await user.click(screen.getByText('持续追新'))
  expect(screen.getByLabelText('启用定时调度')).not.toBeChecked()
  expect(screen.getByLabelText('列表数组路径')).toHaveValue('$.result.data.edited')
  await user.clear(screen.getByLabelText('列表保存上限'))
  await user.click(preset)
  expect(screen.getByLabelText('列表数组路径')).toHaveValue('$.result.data')
  expect(screen.getByLabelText('详情适配器')).toHaveValue('web.html.detail')
  expect(screen.getByLabelText('列表保存上限')).toHaveValue(10000)
  await user.click(screen.getByText('保存'))
  await waitFor(() => expect(saved).toHaveBeenCalledOnce())
  expect(write.mock.calls[0][0]).toMatchObject({
    input: {
      channelName: '新渠道',
      writeMode: 'skip',
      scheduleJson: '{"enabled":false,"interval_seconds":360}',
    },
  })
})

it('手动切换列表重选详情，快讯临时锁定写入模式，历史同码仅随原列表保留', async () => {
  const { user, write, saved } = openNewsEditor({
    ...channel,
    detailAdapter: channel.sourceAdapter,
    writeMode: 'append',
  })
  const source = await screen.findByLabelText('列表适配器')
  const detail = screen.getByLabelText('详情适配器')
  expect(detail).toHaveValue('')
  await user.click(screen.getByText('新浪财经滚动'))
  expect(screen.getByLabelText('写入模式')).toHaveValue('append')
  await user.selectOptions(source, 'glh.live.list')
  expect(detail).toHaveValue('glh.live.detail')
  expect(detail.querySelectorAll('option')).toHaveLength(1)
  expect(screen.getByLabelText('写入模式')).toHaveValue('skip')
  await user.selectOptions(source, 'web.json.list')
  expect(detail).toHaveValue('web.json.detail')
  expect(detail.querySelectorAll('option')).toHaveLength(2)
  expect(screen.queryByText('单条试采')).toBeNull()
  expect(screen.getByLabelText('写入模式')).toHaveValue('append')
  await user.selectOptions(source, 'old')
  expect(detail).toHaveValue('')
  await user.click(screen.getByText('保存'))
  await waitFor(() => expect(saved).toHaveBeenCalledOnce())
  expect(write.mock.calls[0][0]).toMatchObject({
    input: { sourceAdapter: 'old', detailAdapter: 'old', extraJson: channel.extraJson },
  })
})

it('套用预设后遇到版本冲突，重试仍保留规则草稿、精确版本与未知嵌套扩展', async () => {
  const extra = '"custom":{"id":9223372036854775807,"tags":["x,}","crawl"]}'
  const item = {
    ...channel,
    extraJson: '{' + extra + '}',
    updateTime: '2026-12-28T12:23:45.123456Z',
  }
  const { user, write, saved } = openNewsEditor(item)
  await user.click(await screen.findByText('新浪财经滚动'))
  await user.click(screen.getByText('持续追新'))
  await user.clear(screen.getByLabelText('每轮批量上限'))
  await user.type(screen.getByLabelText('每轮批量上限'), '7')
  await user.type(screen.getByLabelText('详情正文选择器'), ' p')
  write.mockRejectedValueOnce(new ApiError(409, 'conflict', '渠道已修改'))
  await user.click(screen.getByText('保存'))
  expect(await screen.findByText('渠道已修改')).toBeVisible()
  expect(screen.getByLabelText('每轮批量上限')).toHaveValue(7)
  expect(screen.getByLabelText('详情正文选择器')).toHaveValue('#artibody p')
  await user.click(screen.getByText('保存'))
  await waitFor(() => expect(saved).toHaveBeenCalledOnce())
  const change = write.mock.calls[1][0]
  expect(change).toEqual(write.mock.calls[0][0])
  if (change.resource !== 'channels' || !change.input) throw new Error('缺少渠道写入')
  expect(change.input.expectedUpdateTime).toBe(item.updateTime)
  expect(change.input.extraJson).toContain(extra)
  expect(JSON.parse(change.input.extraJson).crawl).toMatchObject({
    batch_limit: 7,
    discovery_limit: 10000,
    detail_path: '#artibody p',
  })
})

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

it('写入冲突后目录刷新失败，重试仍保留渠道草稿和原始版本', async () => {
  const item = { ...channel, updateTime: '2026-12-28T00:00:00.123456Z' }
  const { user, write, catalog, saved } = openEditor({ kind: 'channel', item })
  const name = await screen.findByLabelText('渠道名称')
  await user.type(name, '草稿')
  await user.selectOptions(screen.getByLabelText('写入模式'), 'append')
  write.mockRejectedValueOnce(new ApiError(409, 'conflict', '渠道已修改'))
  catalog.mockRejectedValueOnce(new Error('目录暂时不可用'))
  await user.click(screen.getByText('保存'))
  expect(await screen.findByText(/目录暂时不可用/)).toBeVisible()
  expect(screen.getByText('渠道已修改')).toBeVisible()
  expect(screen.getByLabelText('渠道名称')).toHaveValue('快讯草稿')
  expect(screen.getByText('保存')).toBeDisabled()
  await user.click(screen.getByText('重试'))
  await waitFor(() => expect(screen.getByText('保存')).toBeEnabled())
  expect(screen.getByLabelText('写入模式')).toHaveValue('append')
  await user.click(screen.getByText('保存'))
  await waitFor(() => expect(saved).toHaveBeenCalledOnce())
  expect(write).toHaveBeenCalledTimes(2)
  expect(write.mock.calls[1][0]).toMatchObject({
    input: { channelName: '快讯草稿', expectedUpdateTime: item.updateTime, writeMode: 'append' },
  })
})

it('未知调度需先确认覆盖，确认后只提交当前可见的间隔字段', async () => {
  const scheduleJson = '{"enabled":true,"interval_seconds":60,"version":2}'
  const { user, write, saved } = openEditor({
    kind: 'channel',
    item: { ...channel, scheduleJson },
  })
  const confirm = await screen.findByLabelText(/确认替换无法识别的调度配置/)
  expect(screen.getByText(/确认替换无法识别的调度配置/)).toHaveTextContent(scheduleJson)
  expect(screen.getByLabelText('启用定时调度')).not.toBeChecked()
  await user.click(screen.getByText('保存'))
  expect(write).not.toHaveBeenCalled()
  await user.click(confirm)
  await user.type(screen.getByLabelText('调度间隔（秒）'), '120')
  await user.click(screen.getByText('保存'))
  await waitFor(() => expect(saved).toHaveBeenCalledOnce())
  expect(write.mock.calls[0][0]).toMatchObject({
    input: { scheduleJson: '{"enabled":false,"interval_seconds":120}' },
  })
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
  expect(screen.getByLabelText('列表保存上限')).toHaveValue(null)
  await user.clear(limit)
  await user.type(limit, '5')
  await user.click(screen.getByText('保存'))
  await waitFor(() => expect(saved).toHaveBeenCalledOnce())
  const change = write.mock.calls[0][0]
  if (change.resource !== 'channels' || !change.input) throw new Error('缺少渠道写入')
  expect(change.input.extraJson).toContain('9223372036854775807')
  expect(JSON.parse(change.input.extraJson).crawl).not.toHaveProperty('discovery_limit')
  expect(JSON.parse(change.input.extraJson)).toMatchObject({
    crawl: { ...crawl, batch_limit: 5 },
    other: [{ crawl: 'x,}' }],
  })
})

it('切换财经预设只替换采集规则，日历与扩展参数可读回并修改', async () => {
  vi.spyOn(api, 'getAdapterCatalog').mockResolvedValue({
    onlineCount: 0,
    reportedCount: 0,
    items: [],
  })
  const { user, write, saved } = openEditor(
    {
      kind: 'channel',
      item: {
        ...channel,
        scheduleJson: '{"enabled":true,"cron":"0 9 * * 1-5","timezone":"Asia/Shanghai"}',
      },
    },
    [
      { code: 'web.json.list', name: 'JSON 列表', type: 'source' },
      { code: 'web.html.list', name: 'HTML 列表', type: 'source' },
      { code: 'web.html.detail', name: 'HTML 详情', type: 'detail' },
    ],
  )
  await user.click(await screen.findByText('新浪财经滚动'))
  expect(screen.getByLabelText('列表数组路径')).toHaveValue('$.result.data')
  expect(screen.getByLabelText('最多页数')).toHaveValue(2)
  expect(screen.getByText(/暂无匹配节点/)).toBeVisible()
  await user.click(screen.getByText('每日经济新闻头条'))
  expect(screen.getByLabelText('列表入口 URL')).toHaveValue('https://www.nbd.com.cn/columns/1161/')
  expect(screen.getByLabelText('五段 cron')).toHaveValue('0 9 * * 1-5')
  const zone = screen.getByLabelText('IANA 时区')
  expect(zone).toHaveValue('Asia/Shanghai')
  await user.clear(zone)
  await user.type(zone, 'UTC')
  await user.click(screen.getByText('保存'))
  await waitFor(() => expect(saved).toHaveBeenCalledOnce())
  const change = write.mock.calls[0][0]
  if (change.resource !== 'channels' || !change.input) throw new Error('缺少渠道写入')
  expect(change.input).toMatchObject({
    sourceAdapter: 'web.html.list',
    detailAdapter: 'web.html.detail',
  })
  expect(JSON.parse(change.input.scheduleJson)).toEqual({
    enabled: true,
    cron: '0 9 * * 1-5',
    timezone: 'UTC',
  })
  expect(change.input.extraJson).toContain('9223372036854775807')
  expect(JSON.parse(change.input.extraJson).crawl.detail_path).toBe('div.g-articl-text')
  expect(JSON.parse(change.input.extraJson).crawl.page_url).toBeUndefined()
})

it.each([
  ['证监会要闻', 'csrc.news.list', 'www.csrc.gov.cn', 'div.detail-news', 1],
  ['同花顺财经要闻', 'ths.today.list', 'news.10jqka.com.cn', 'div.news-content-parsed', 2],
] as const)('只为已登记的%s填入同站 HTML 规则', async (name, source, host, path, pages) => {
  vi.spyOn(api, 'getAdapterCatalog').mockResolvedValue({
    onlineCount: 0,
    reportedCount: 0,
    items: [],
  })
  const { user, write, saved } = openEditor({ kind: 'channel', item: channel }, [
    { code: source, name: '专用列表', type: 'source' },
    { code: 'web.html.detail', name: 'HTML 详情', type: 'detail' },
    { code: 'web.json.detail', name: 'JSON 详情', type: 'detail' },
  ])
  await user.click(await screen.findByRole('button', { name }))
  expect(screen.queryByText('JSON 详情')).toBeNull()
  expect(screen.queryByText(name === '证监会要闻' ? '同花顺财经要闻' : '证监会要闻')).toBeNull()
  expect(screen.getByText(/暂无匹配节点/)).toBeVisible()
  await user.click(screen.getByText('保存'))
  await waitFor(() => expect(saved).toHaveBeenCalledOnce())
  const change = write.mock.calls[0][0]
  if (change.resource !== 'channels' || !change.input) throw new Error('缺少渠道写入')
  expect(change.input).toMatchObject({ sourceAdapter: source, detailAdapter: 'web.html.detail' })
  expect(change.input.extraJson).toContain('9223372036854775807')
  const { crawl } = JSON.parse(change.input.extraJson)
  expect(new URL(crawl.list_url).host).toBe(host)
  expect(crawl).toMatchObject({ max_pages: pages, detail_path: path, batch_limit: 1 })
})

it('新建预设追新，试采限制单条，切换保留来源并能保存追新模式', async () => {
  vi.spyOn(api, 'getAdapterCatalog').mockResolvedValue({
    onlineCount: 0,
    reportedCount: 0,
    items: [],
  })
  const { user, write, saved } = openEditor({ kind: 'channel' }, [
    { code: 'ths.today.list', name: '同花顺列表', type: 'source' },
    { code: 'web.html.detail', name: '详情', type: 'detail' },
  ])
  await user.click(await screen.findByText('同花顺财经要闻'))
  await user.type(screen.getByLabelText('渠道名称'), '追新')
  expect(screen.getByLabelText('每轮批量上限')).toHaveValue(20)
  expect(screen.getByLabelText('列表保存上限')).toHaveValue(10000)
  expect(screen.getByLabelText('写入模式')).toHaveValue('skip')
  await user.click(screen.getByText('单条试采'))
  expect(screen.getByLabelText('每轮批量上限')).toHaveValue(1)
  expect(screen.getByLabelText('写入模式')).toHaveValue('overwrite')
  expect(screen.queryByLabelText('列表保存上限')).toBeNull()
  await user.clear(screen.getByLabelText('每轮批量上限'))
  await user.type(screen.getByLabelText('每轮批量上限'), '4')
  await user.click(screen.getByText('单条试采'))
  expect(screen.getByLabelText('每轮批量上限')).toHaveValue(1)
  await user.click(screen.getByText('持续追新'))
  await user.click(screen.getByText('保存'))
  await waitFor(() => expect(saved).toHaveBeenCalledOnce())
  const change = write.mock.calls[0][0]
  if (change.resource !== 'channels' || !change.input) throw new Error('缺少渠道写入')
  expect(change.input.writeMode).toBe('skip')
  expect(JSON.parse(change.input.extraJson).crawl.batch_limit).toBe(20)
  expect(JSON.parse(change.input.extraJson).crawl.discovery_limit).toBe(10000)
  expect(JSON.parse(change.input.scheduleJson).enabled).toBe(false)
})

it.each(['skip', 'overwrite', 'append'])('回显已保存的列表预算并按 %s 模式提交', async (mode) => {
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
    batch_limit: 2,
    discovery_limit: 50,
  }
  const { user, write, saved } = openEditor({
    kind: 'channel',
    item: {
      ...channel,
      sourceAdapter: 'web.json.list',
      detailAdapter: 'web.html.detail',
      extraJson: JSON.stringify({ crawl }),
    },
  })
  const budget = await screen.findByLabelText('列表保存上限')
  expect(budget).toHaveValue(50)
  await user.clear(budget)
  await user.type(budget, '10001')
  await user.click(screen.getByText('保存'))
  expect(write).not.toHaveBeenCalled()
  await user.clear(budget)
  await user.type(budget, '100')
  await user.selectOptions(screen.getByLabelText('写入模式'), mode)
  await user.click(screen.getByText('保存'))
  await waitFor(() => expect(saved).toHaveBeenCalledOnce())
  const change = write.mock.calls[0][0]
  if (change.resource !== 'channels' || !change.input) throw new Error('缺少渠道写入')
  const rule = JSON.parse(change.input.extraJson).crawl
  expect(rule.batch_limit).toBe(2)
  expect(rule.discovery_limit).toBe(mode === 'skip' ? 100 : undefined)
})

it.each([
  ['华尔街见闻免费文章', 'wscn.article', 'api-one-wscn.awtmt.com', 'id', '$.data.content'],
  ['东方财富财经导读', 'eastmoney.news', 'newsinfo.eastmoney.com', 'code', '$.data.Art_Content'],
])('保存%s的固定 JSON 规则时保留预算和原有扩展', async (name, code, host, key, path) => {
  vi.spyOn(api, 'getAdapterCatalog').mockResolvedValue({
    onlineCount: 0,
    reportedCount: 0,
    items: [],
  })
  const { user, write, saved } = openEditor({ kind: 'channel', item: channel }, [
    { code: code + '.list', name: '专用列表', type: 'source' },
    { code: code + '.detail', name: '配套详情', type: 'detail' },
    { code: 'web.json.detail', name: '通用详情', type: 'detail' },
  ])
  await user.click(await screen.findByRole('button', { name }))
  expect(screen.queryByText('通用详情')).toBeNull()
  expect(screen.getByLabelText('稿件编号字段')).toHaveAttribute('readonly')
  expect(screen.getByLabelText('详情域名')).toHaveValue(host)
  await user.click(screen.getByText('保存'))
  await waitFor(() => expect(saved).toHaveBeenCalledOnce())
  const change = write.mock.calls[0][0]
  if (change.resource !== 'channels' || !change.input) throw new Error('缺少渠道写入')
  expect(change.input).toMatchObject({
    sourceAdapter: code + '.list',
    detailAdapter: code + '.detail',
  })
  expect(change.input.extraJson).toContain('9223372036854775807')
  expect(JSON.parse(change.input.extraJson).crawl).toMatchObject({
    detail_host: host,
    link_path: key,
    detail_path: path,
    max_pages: 1,
    batch_limit: 1,
  })
})

it.each([
  ['格隆汇快讯', 'glh.live', 30, 'content'],
  ['同花顺快讯', 'ths.flash', 100, 'digest'],
] as const)('保存%s时固定双页与跳过重复，不能截断半页', async (name, code, limit, field) => {
  vi.spyOn(api, 'getAdapterCatalog').mockResolvedValue({
    onlineCount: 0,
    reportedCount: 0,
    items: [],
  })
  const { user, write, saved } = openEditor({ kind: 'channel', item: channel }, [
    { code: code + '.list', name: '快讯列表', type: 'source' },
    { code: code + '.detail', name: '快讯全文', type: 'detail' },
  ])
  await user.click(await screen.findByRole('button', { name }))
  expect(screen.queryByText('单条试采')).toBeNull()
  expect(screen.getByLabelText('写入模式')).toHaveValue('skip')
  expect(screen.getByLabelText('每轮批量上限')).toHaveAttribute('readonly')
  expect(screen.getByLabelText('分页地址模板')).toHaveAttribute('readonly')
  expect(screen.queryByLabelText('列表保存上限')).toBeNull()
  await user.click(screen.getByText('保存'))
  await waitFor(() => expect(saved).toHaveBeenCalledOnce())
  const change = write.mock.calls[0][0]
  if (change.resource !== 'channels' || !change.input) throw new Error('缺少渠道写入')
  expect(change.input).toMatchObject({
    writeMode: 'skip',
    sourceAdapter: code + '.list',
    detailAdapter: code + '.detail',
  })
  expect(JSON.parse(change.input.extraJson).crawl).toMatchObject({
    max_pages: 2,
    batch_limit: limit,
    detail_path: field,
  })
  expect(JSON.parse(change.input.extraJson).crawl.discovery_limit).toBeUndefined()
})
