import { afterEach, describe, expect, it, vi } from 'vitest'
import { getChannel, pauseChannel, runChannel, writeConfiguration } from './endpoints/channels'
import { replayArticles } from './endpoints/operations'
import { buildQuery } from './client'
import { ApiError, isApiError } from './errors'

describe('api client helpers', () => {
  it('builds query strings and skips empty values', () => {
    expect(buildQuery({ page: 1, status: undefined, channelId: null, empty: '' })).toBe('?page=1')
    expect(buildQuery({})).toBe('')
  })

  it('creates typed api errors', () => {
    const error = new ApiError(409, 'conflict', '状态已变化')
    expect(isApiError(error)).toBe(true)
    expect(error.status).toBe(409)
    expect(error.code).toBe('conflict')
  })
})

describe('端点成功回执', () => {
  afterEach(() => vi.unstubAllGlobals())

  const category = { name: '新闻', sortNo: 1, status: 'enabled', parentId: null }

  it.each(['', 'null', 'false', '<html>网关错误</html>'])('拒绝无效查询结果 %s', async (body) => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(new Response(body)))
    await expect(getChannel(1)).rejects.toMatchObject({ status: 200, code: 'invalid_response' })
  })

  it.each([{}, { taskId: 1 }, { id: 0 }, { id: -1 }, { id: 1.5 }, { id: '3' }, { id: 2 ** 53 }])(
    '拒绝缺少有效重放作业编号的响应 %j',
    async (body) => {
      vi.stubGlobal('fetch', vi.fn().mockResolvedValue(Response.json(body, { status: 202 })))
      await expect(replayArticles({ fromId: 1, toId: 2, requestId: 'one' })).rejects.toMatchObject({
        status: 202,
        code: 'invalid_response',
      })
    },
  )

  it('立即采集只接受 202 和任务编号，不能用普通编号或空响应代替', async () => {
    vi.stubGlobal(
      'fetch',
      vi
        .fn()
        .mockResolvedValueOnce(Response.json({ taskId: 7 }))
        .mockResolvedValueOnce(Response.json({ id: 7 }, { status: 202 }))
        .mockResolvedValueOnce(new Response(null, { status: 204 }))
        .mockResolvedValueOnce(Response.json({ taskId: 7 }, { status: 202 })),
    )
    await expect(runChannel(1)).rejects.toMatchObject({ code: 'invalid_response', status: 200 })
    await expect(runChannel(1)).rejects.toMatchObject({ code: 'invalid_response', status: 202 })
    await expect(runChannel(1)).rejects.toMatchObject({ code: 'invalid_response', status: 204 })
    await expect(runChannel(1)).resolves.toEqual({ taskId: 7 })
  })

  it('新增分类必须有编号，修改、删除和暂停只接受无内容确认', async () => {
    const change = { resource: 'channel-categories', input: category } as const
    vi.stubGlobal(
      'fetch',
      vi
        .fn()
        .mockResolvedValueOnce(Response.json({}, { status: 201 }))
        .mockResolvedValueOnce(Response.json({ id: 1 }, { status: 201 }))
        .mockResolvedValueOnce(new Response(null, { status: 204 }))
        .mockResolvedValueOnce(new Response(null, { status: 204 }))
        .mockResolvedValueOnce(Response.json({})),
    )
    await expect(writeConfiguration(change)).rejects.toMatchObject({ code: 'invalid_response' })
    await expect(writeConfiguration(change)).resolves.toEqual({ id: 1 })
    await expect(writeConfiguration({ ...change, id: 1 })).resolves.toBeUndefined()
    await expect(
      writeConfiguration({ resource: change.resource, id: 1, remove: true }),
    ).resolves.toBeUndefined()
    await expect(pauseChannel(1)).rejects.toMatchObject({ code: 'invalid_response' })
  })

  it('保留冲突信息、网关状态和读取中断', async () => {
    const aborted = new DOMException('用户取消', 'AbortError')
    vi.stubGlobal(
      'fetch',
      vi
        .fn()
        .mockResolvedValueOnce(
          Response.json({ error: 'conflict', message: '状态已变化' }, { status: 409 }),
        )
        .mockResolvedValueOnce(new Response('<html>错误</html>', { status: 502 }))
        .mockResolvedValueOnce({ status: 200, text: () => Promise.reject(aborted) }),
    )
    await expect(pauseChannel(1)).rejects.toMatchObject({
      status: 409,
      code: 'conflict',
      message: '状态已变化',
    })
    await expect(getChannel(1)).rejects.toMatchObject({
      status: 502,
      code: 'http_502',
      message: 'http_502',
    })
    await expect(getChannel(1)).rejects.toBe(aborted)
  })
})
