import { isPositiveInt, patchParams } from '../lib/listParams'
import { ApiError } from './errors'
import type { PageResponse } from './types'

/**
 * 拼接查询字符串。
 *
 * undefined / null / 空串会被跳过，避免把无效筛选发给后端。
 * @param params 键值筛选集合。
 * @returns 以 ? 开头的查询串；没有有效参数时返回空串。
 */
export function buildQuery(
  params: Record<string, string | number | boolean | null | undefined>,
): string {
  const query = patchParams(undefined, params).toString()
  return query ? `?${query}` : ''
}

/**
 * 所有同源请求共用错误归一化。成功响应也必须满足端点的状态和载荷要求，
 * 防止网关返回的空响应或 HTML 被当成查询结果或写入确认。
 * @param path 以 /api 开头的同源路径。
 * @param init 请求选项，有 JSON 请求体时自动补充 Content-Type。
 * @param expected 端点约定的成功状态，查询默认返回 200。
 * @returns 查询或回执的 JSON 对象或数组，约定无内容的命令返回 undefined。
 */
export async function apiRequest<T>(
  path: string,
  init: RequestInit = {},
  expected: 200 | 201 | 202 | 204 = 200,
): Promise<T> {
  const headers = new Headers(init.headers)
  if (init.body && !headers.has('Content-Type')) {
    headers.set('Content-Type', 'application/json')
  }

  const response = await fetch(path, { ...init, headers })
  const { status } = response
  if (status === 204 && expected === 204) return undefined as T

  // 读取中断应当传播给查询层，仅容忍错误体无法解析。
  const text = await response.text()
  let payload: unknown
  try {
    payload = JSON.parse(text)
  } catch {
    payload = null
  }

  if (!response.ok) {
    const error = payload as { error?: unknown; message?: unknown } | null
    throw typeof error?.error === 'string'
      ? new ApiError(
          status,
          error.error,
          typeof error.message === 'string' ? error.message : undefined,
        )
      : new ApiError(status, `http_${status}`)
  }
  if (status !== expected || !payload || typeof payload !== 'object') throw invalidResponse(status)
  return payload as T
}

/**
 * 写操作可能已经生效，缺少回执时不能提示自动重发。
 * @param status 实际收到的 HTTP 状态。
 * @returns 只含本地说明的协议错误。
 */
function invalidResponse(status: number) {
  return new ApiError(status, 'invalid_response', '响应异常，请核对结果')
}

/**
 * 拼路径或提交关联编号前再次校验，防止旧缓存或调用方绕开响应检查。
 * @param id 请求目标的数字主键。
 * @returns 可直接使用的原编号，拒绝字符串和已舍入的数字。
 */
export function targetId(id: unknown) {
  if (!isPositiveInt(id)) throw new ApiError(400, 'validation', '编号无效')
  return id
}

interface Identified {
  id: number
}

/**
 * 任一记录缺少可定位的主键时拒绝整批，不能过滤后继续展示与总数不符的列表。
 * @param rows 未进入查询缓存的响应行。
 */
function checkRows(rows: Identified[]) {
  if (!Array.isArray(rows) || rows.some((row) => !isPositiveInt(row?.id)))
    throw invalidResponse(200)
}

/**
 * 只核对行主键，快照、正文和 UUID 不参与转型。
 * @param path 返回数组的查询路径。
 * @returns 可按主键操作的完整列表。
 */
export async function apiRows<T extends Identified>(path: string) {
  const rows = await apiRequest<T[]>(path)
  checkRows(rows)
  return rows
}

/**
 * 分页响应必须包含列表，错发的数组不能当成空页。
 * @param path 已含筛选条件的查询路径。
 * @param init 请求取消等选项。
 * @param expectedPage 连续阅读时核对页码与分页边界，禁止错误页进入目标缓存。
 * @returns 核对行主键后的原始分页结果。
 */
export async function apiPage<T extends Identified>(
  path: string,
  init?: RequestInit,
  expectedPage?: number,
) {
  const page = await apiRequest<PageResponse<T>>(path, init)
  checkRows(page.items)
  if (expectedPage !== undefined) {
    // 结果收缩时允许越界空页，有记录时其末行必须落在本次响应的总数内。
    const count = page.items.length
    if (
      page.page !== expectedPage ||
      !isPositiveInt(page.pageSize) ||
      !Number.isSafeInteger(page.total) ||
      page.total < 0 ||
      count > page.pageSize ||
      (count && (expectedPage - 1) * page.pageSize + count > page.total)
    )
      throw invalidResponse(200)
  }
  return page
}

/**
 * 详情与请求共用同一主键，避免错误的响应成为抽屉或后续写操作的目标。
 * @param path 不含尾部斜线的集合路径。
 * @param id 请求的记录编号。
 * @param init 请求取消等选项。
 * @returns 已确认归属的记录。
 */
export async function apiDetail<T extends Identified>(
  path: string,
  id: number,
  init?: RequestInit,
) {
  const row = await apiRequest<T>(path + '/' + targetId(id), init)
  if (row.id !== id) throw invalidResponse(200)
  return row
}

/**
 * 无返回值的操作只有收到 204 才触发页面成功回调。
 * @param path 命令路径。
 * @param init 默认使用 POST，配置修改和删除可指定方法。
 * @returns 操作已确认的完成信号。
 */
export function apiCommand(path: string, init: RequestInit = { method: 'POST' }) {
  return apiRequest<void>(path, init, 204)
}

/**
 * 创建资源或提交作业时验证定位编号，避免精度丢失后跳转到其他记录。
 * @param path 提交路径。
 * @param status 创建或受理的约定状态。
 * @param key 端点返回的编号字段。
 * @param input 可选的 JSON 请求体。
 * @returns 带有可精确表示的正整数编号的回执。
 */
export async function apiReceipt<K extends 'id' | 'taskId'>(
  path: string,
  status: 201 | 202,
  key: K,
  input?: unknown,
) {
  const receipt = await apiRequest<Record<K, number>>(
    path,
    { method: 'POST', body: JSON.stringify(input) },
    status,
  )
  if (!isPositiveInt(receipt[key])) throw invalidResponse(status)
  return receipt
}
