/** 与过滤器共用状态词表，保留服务端未知值。 */
export const execLabels: Record<string, string> = {
  pending: '待执行',
  running: '执行中',
  failed: '失败',
  success: '成功',
}
export const dataLabels: Record<string, string> = {
  normal: '正常',
  filtered: '已过滤',
  dead: '失效',
  paywalled: '需付费',
}
