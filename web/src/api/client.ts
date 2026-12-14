import { ApiError } from './errors'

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
  const search = new URLSearchParams()
  for (const [key, value] of Object.entries(params)) {
    if (value === undefined || value === null || value === '') {
      continue
    }
    search.set(key, String(value))
  }
  const query = search.toString()
  return query ? `?${query}` : ''
}

/**
 * 唯一 HTTP 出口。
 *
 * 统一处理同源请求、JSON 与错误归一化。用户系统已按 ADR 0014 暂缓移除：
 * 无 CSRF 注入与 401 登录跳转；未来用户系统回归时按 auth.md 恢复。
 * @param path 以 /api 开头的同源路径。
 * @param init fetch 选项；body 为 JSON 字符串时自动补 Content-Type。
 * @returns 解析后的响应体；204 返回 undefined。
 */
export async function apiRequest<T>(path: string, init: RequestInit = {}): Promise<T> {
  const headers = new Headers(init.headers)

  if (init.body && !headers.has('Content-Type')) {
    headers.set('Content-Type', 'application/json')
  }

  const response = await fetch(path, {
    ...init,
    headers,
  })

  if (response.status === 204) {
    return undefined as T
  }

  const text = await response.text()
  const payload = parseJson(text)

  if (!response.ok) {
    throw toApiError(response.status, payload)
  }

  return payload as T
}

/**
 * 把后端错误体转换为 ApiError；非 JSON 错误体保留 HTTP 状态码。
 * @param status HTTP 状态码。
 * @param payload 已解析的响应体，可能是 null 或任意 JSON。
 * @returns 统一的前端错误对象。
 */
function toApiError(status: number, payload: unknown): ApiError {
  if (isApiErrorPayload(payload)) {
    return new ApiError(status, payload.error, payload.message)
  }
  return new ApiError(status, `http_${status}`)
}

/**
 * 容错解析 JSON；代理或网关可能返回 HTML 错误页。
 * @param text 原始响应文本。
 * @returns 解析后的 JSON；空文本或解析失败返回 null。
 */
function parseJson(text: string): unknown {
  if (!text) {
    return null
  }
  try {
    return JSON.parse(text) as unknown
  } catch {
    return null
  }
}

/**
 * 判断响应体是否包含后端错误码。
 * @param value 任意响应体。
 * @returns 具备 string error 字段时返回 true。
 */
function isApiErrorPayload(value: unknown): value is { error: string; message?: string } {
  return (
    typeof value === 'object' &&
    value !== null &&
    'error' in value &&
    typeof (value as { error?: unknown }).error === 'string'
  )
}
