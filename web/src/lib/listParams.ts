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
 * 分类和渠道筛选可查询正 Int64，只有安全整数才能参与本地选中与编辑。
 * @param params 当前地址，显式空值或重复值不能当成未指定。
 * @param key 单值编号字段。
 * @returns 缺省为 undefined，非法为 null，超出安全范围的合法编号保留原文。
 */
export function filterId(params: URLSearchParams, key: string) {
  const values = params.getAll(key)
  if (!values.length) return
  const value = values[0]
  if (
    values.length !== 1 ||
    !/^0*[1-9]\d{0,18}$/.test(value) ||
    BigInt(value) > 9223372036854775807n
  )
    return null
  return positiveInt(value) ?? value
}

/**
 * 仅从本次提交的表单读取指定文本条件，保留空串供局部更新清除旧筛选。
 * @param form 当前列表的筛选表单。
 * @param keys 属于该列表的输入框或单选字段名。
 * @returns 去除首尾空白的筛选值。
 */
export function filterFields(form: HTMLFormElement, keys: string[]) {
  const fields = new FormData(form)
  return Object.fromEntries(keys.map((key) => [key, String(fields.get(key) ?? '').trim()]))
}

/**
 * 只改动当前区域负责的字段，避免分页或清空条件时覆盖同页其他筛选。
 * @param current 本次导航的参数快照。
 * @param changes 新的筛选值，仅空串、null 和 undefined 清除条件，保留零值和 false。
 * @param reset 写入前要移除的旧条件，允许随后指定新页码。
 * @returns 新的参数，保留未修改字段的顺序和多值。
 */
export function patchParams(
  current: URLSearchParams | undefined,
  changes: Record<string, string | number | boolean | null | undefined>,
  reset: string[] = [],
) {
  const next = new URLSearchParams(current)
  for (const key of reset) next.delete(key)
  for (const [key, value] of Object.entries(changes)) {
    if (value === null || value === undefined || value === '') next.delete(key)
    else next.set(key, String(value))
  }
  return next
}

/**
 * 渠道和任务列表共用单项筛选规则。保留当前地址快照，便于回退恢复原列表。
 * @param current 当前查询参数。
 * @param key 要修改的筛选字段或页码。
 * @param value 新值，空字符串或 null 表示清除。
 * @returns 新的查询参数。筛选变化时回到第一页，翻页时保留其他条件。
 */
export function listParams(current: URLSearchParams, key: string, value: string | null) {
  return patchParams(current, { [key]: value }, key === 'page' ? [] : ['page'])
}
