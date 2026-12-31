import { afterEach, describe, expect, it, vi } from 'vitest'
import {
  getChannel,
  listChannelCategories,
  listChannels,
  pauseChannel,
  resumeChannel,
  runChannel,
  writeConfiguration,
} from './endpoints/channels'
import {
  getArticle,
  listArticleFaults,
  listArticleJobs,
  listArticles,
  listDetailFaults,
  replayArticles,
  resumeArticleFault,
  resumeArticleJob,
  resumeDetailFault,
  resumeHost,
} from './endpoints/operations'
import { listDetails, listSources, readRaw } from './endpoints/raw-data'
import { cancelTask, getTask, listTasks, retryTask } from './endpoints/tasks'

const paging = { page: 1, pageSize: 20 }
const invalid = { status: 200, code: 'invalid_response' }
const unsafe = Number.MAX_SAFE_INTEGER + 1
const reviewId = '32cac01c-daeb-43f9-9c89-549132099751'

afterEach(() => vi.unstubAllGlobals())

describe('查询主键与操作对象', () => {
  it.each([
    { page: 1 },
    { pageSize: 0 },
    { pageSize: 1.5 },
    { total: -1 },
    { total: 1 },
    { total: '2' },
    { items: [{ id: 4 }, { id: 5 }] },
  ])('错误分页不能写入连续阅读的目标缓存 %j', async (patch) => {
    const page = { page: 2, pageSize: 1, total: 2, items: [{ id: 5 }], ...patch }
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(Response.json(page)))
    await expect(listArticles({ q: '', status: '', page: 2 })).rejects.toMatchObject(invalid)
  })

  // 直接模拟网络原文。构造 JS 对象再序列化会在测试开始前合并这两个编号。
  const rows = '[{"id":9007199254740992},{"id":9007199254740993}]'
  const paged = '{"items":' + rows + '}'
  it.each([
    ['任务', paged, () => listTasks(paging)],
    ['文章', paged, () => listArticles({ q: '', status: '', page: 1 })],
    ['资源', paged, () => listSources(paging)],
    ['详情', paged, () => listDetails(1, 1)],
    ['渠道', paged, () => listChannels(paging)],
    ['分类', rows, listChannelCategories],
    ['作业', paged, () => listArticleJobs({ id: '', status: '', kind: '', page: 1 })],
    ['文章隔离', rows, () => listArticleFaults(0)],
    ['详情隔离', rows, () => listDetailFaults(0)],
  ] as const)('%s 不向缓存交付已被舍入的主键', async (_, body, read) => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(new Response(body)))
    await expect(read()).rejects.toMatchObject(invalid)
  })

  it.each([
    ['9007199254740993', '9007199254740994', '0'],
    ['5', '9007199254740993', '8'],
    ['5', '18', '9007199254740993'],
    ['5', '9007199254740991', '9007199254740991'],
    ['0', '18', '0'],
    ['5', '4', '0'],
    ['5', '18', '4'],
    ['5', '18', '19'],
    ['5', '18', '-1'],
    ['5', '18', 'null'],
    ['5', '18', '"8"'],
    ['5', '18', '8.5'],
  ])('重放 [%s, %s] 的游标 %s 不可续读时只屏蔽本行位置', async (from, to, last) => {
    // 保留线上 JSON 数字的十进制原文，确保被测路径真正经历解码和精度损失。
    const body = `{"items":[
      {"id":1,"kind":"replay","status":"paused","fromId":${from},"toId":${to},"lastId":${last}},
      {"id":2,"kind":"replay","status":"paused","fromId":5,"toId":18,"lastId":0,"updatedAt":"2026-12-23T09:00:00Z"}
    ]}`
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(new Response(body)))
    const { items } = await listArticleJobs({ id: '', kind: '', status: '', page: 1 })
    expect(items).toMatchObject([
      { id: 1, fromId: null, toId: null, lastId: null, resume: null },
      { id: 2, fromId: 5, toId: 18, lastId: 0, resume: { id: 2, nextId: 5 } },
    ])
  })

  it('仅暂停重放可从安全边界继续，完成末条、排队和增量记录保留原游标', async () => {
    const limit = Number.MAX_SAFE_INTEGER
    const job = {
      kind: 'replay',
      fromId: 5,
      toId: limit,
      lastId: limit - 1,
      updatedAt: '2026-12-23T09:00:00Z',
    }
    const items = [
      { ...job, id: 1, status: 'paused' },
      { ...job, id: 2, status: 'paused', fromId: limit, lastId: 0 },
      { ...job, id: 3, status: 'completed', lastId: limit },
      { ...job, id: 4, status: 'queued' },
      { id: 5, kind: 'incremental', status: 'completed', lastId: 8 },
    ]
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(Response.json({ items })))
    const page = await listArticleJobs({ id: '', kind: '', status: '', page: 1 })
    expect(page.items).toMatchObject(items)
    expect(page.items.map((row) => row.resume)).toMatchObject([
      { id: 1, nextId: limit },
      { id: 2, nextId: limit },
      null,
      null,
      null,
    ])
  })

  it('分页与数组响应不能互换', async () => {
    vi.stubGlobal(
      'fetch',
      vi
        .fn()
        .mockResolvedValueOnce(Response.json([]))
        .mockResolvedValueOnce(Response.json({ items: [] })),
    )
    await expect(listTasks(paging)).rejects.toMatchObject(invalid)
    await expect(listChannelCategories()).rejects.toMatchObject(invalid)
  })

  it.each([null, {}, { id: '7' }, { id: 0 }, { id: -1 }, { id: 1.5 }])(
    '拒绝混有无效主键的列表 %j',
    async (row) => {
      vi.stubGlobal('fetch', vi.fn().mockResolvedValue(Response.json({ items: [{ id: 1 }, row] })))
      await expect(listTasks(paging)).rejects.toMatchObject(invalid)
    },
  )

  it.each([
    ['任务', getTask],
    ['渠道', getChannel],
    ['文章', getArticle],
    ['原文', (id: number) => readRaw('details', id, new AbortController().signal)],
  ] as const)('%s 详情必须与请求主键一致', async (_, read) => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(Response.json({ id: 8 })))
    await expect(read(7)).rejects.toMatchObject(invalid)
  })

  it('只核对主键，保留大整数正文、任务快照和原始字节', async () => {
    const text = '{"id":9007199254740993}'
    const raw = { id: 1, rawEncoding: 'base64', rawBase64: btoa(text) }
    vi.stubGlobal(
      'fetch',
      vi
        .fn()
        .mockResolvedValueOnce(Response.json({ id: 1, body: text }))
        .mockResolvedValueOnce(Response.json({ id: 1, taskDetailJson: text, nodeId: reviewId }))
        .mockResolvedValueOnce(Response.json(raw)),
    )
    expect((await getArticle(1)).body).toBe(text)
    expect(await getTask(1)).toMatchObject({ nodeId: reviewId, taskDetailJson: text })
    expect(await readRaw('sources', 1, new AbortController().signal)).toEqual(raw)
  })

  it('写操作在发请求前再次拒绝失真的目标或关联编号', async () => {
    const send = vi.fn().mockResolvedValue(new Response(null, { status: 204 }))
    vi.stubGlobal('fetch', send)
    const actions = [
      () => retryTask(unsafe),
      () => cancelTask(-1),
      () => pauseChannel(unsafe),
      () => resumeChannel(0),
      () => runChannel(1.5),
      () => writeConfiguration({ resource: 'channels', id: unsafe, remove: true }),
      () =>
        writeConfiguration({
          resource: 'channel-categories',
          input: { name: '新闻', sortNo: 1, status: 'active', parentId: unsafe },
        }),
      () => replayArticles({ fromId: 1, toId: unsafe, requestId: reviewId }),
      () => resumeArticleJob(unsafe),
      () => resumeArticleFault(unsafe),
      () => resumeDetailFault(unsafe),
      () => resumeHost('7'),
    ]
    for (const action of actions) {
      await expect(action()).rejects.toMatchObject({
        code: 'validation',
      })
    }
    expect(send).not.toHaveBeenCalled()
  })

  it('正安全整数上界和主机核对 UUID 分别指向原操作', async () => {
    const send = vi.fn().mockResolvedValue(new Response(null, { status: 204 }))
    vi.stubGlobal('fetch', send)
    await retryTask(Number.MAX_SAFE_INTEGER)
    await resumeHost(reviewId)
    expect(send.mock.calls.map(([path]) => path)).toEqual([
      '/api/tasks/9007199254740991/retry',
      '/api/host-reviews/' + reviewId + '/resume',
    ])
  })
})
