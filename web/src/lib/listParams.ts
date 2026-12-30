/** 节点筛选和主机许可都使用标准 UUID 文本，不能与数字主键混用。 */
export const UUID = /^[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}$/i

/**
 * 数值主键离开安全整数范围后，相邻记录可能解码为同一值。
 * @param value 尚未信任的编号。
 * @returns 能否无损用于请求和定位。
 */
export function isPositiveInt(value: unknown): value is number {
  return typeof value === 'number' && Number.isSafeInteger(value) && value > 0
}

/**
 * 路由中的编号和页码不能因数值舍入而指向另一条记录。
 * @param value 路径或查询参数，允许缺失。
 * @returns 可精确表示的正整数。无效时由使用方决定回退值。
 */
export function positiveInt(value: string | null | undefined) {
  // 先排除小数、指数等写法，避免超精度小数在转换时被舍入成整数。
  if (!value || !/^\d+$/.test(value)) return
  const id = Number(value)
  return isPositiveInt(id) ? id : undefined
}

/**
 * 渠道和任务列表共用单项筛选规则。保留当前地址快照，便于回退恢复原列表。
 * @param current 当前查询参数。
 * @param key 要修改的筛选字段或页码。
 * @param value 新值，空字符串或 null 表示清除。
 * @returns 新的查询参数。筛选变化时回到第一页，翻页时保留其他条件。
 */
export function listParams(current: URLSearchParams, key: string, value: string | null) {
  const next = new URLSearchParams(current)
  if (value) next.set(key, value)
  else next.delete(key)
  if (key !== 'page') next.delete('page')
  return next
}
