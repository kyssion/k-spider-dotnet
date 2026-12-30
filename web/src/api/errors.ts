/**
 * 前端统一的 API 错误。
 *
 * 只保留稳定错误码与 HTTP 状态，页面按 code/status 决定提示与重试；
 * 不把后端堆栈或内部消息直接透出到 UI。
 */
export class ApiError extends Error {
  readonly status: number
  readonly code: string

  constructor(status: number, code: string, message?: string) {
    // 启停和取消的冲突响应通常只有错误码，其他端点给出的具体冲突原因优先展示。
    super(message ?? (status === 409 ? '状态已变化，请核对后再操作' : code))
    this.name = 'ApiError'
    this.status = status
    this.code = code
  }
}

/**
 * 类型守卫：避免页面 catch 后对 unknown 直接取属性。
 * @param error catch 到的未知值。
 * @returns 是 ApiError 时返回 true。
 */
export function isApiError(error: unknown): error is ApiError {
  return error instanceof ApiError
}

/**
 * 写冲突说明提交依据已失效，须重读并阻止复用原确认。
 * @param error 写请求返回的错误。
 * @returns 仅 HTTP 409 表示状态冲突。
 */
export function isConflict(error: unknown): boolean {
  return isApiError(error) && error.status === 409
}
