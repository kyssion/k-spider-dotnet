import type { ChannelHealth, MonitorAlert, Operations } from '../../api/endpoints/operations'
import { isPositiveInt, positiveInt } from '../../lib/listParams'

/**
 * 只把监控器明确给出的前缀与当前渠道快照关联。冲突列表须完整匹配，其他文本原样展示。
 * @param message 服务端告警原文。
 * @param known 本次响应中的渠道编号。
 * @returns 已核对的渠道、任务编号，缺失时不生成跳转。
 */
export function alertTarget(message: string, known: Set<number>) {
  const channel = Number(/^渠道 ([1-9]\d*) /.exec(message)?.[1])
  const id = Number.isSafeInteger(channel) && known.has(channel) ? channel : undefined
  const conflict =
    id && /^渠道 \d+ 在途任务冲突 #([1-9]\d*(?:、#[1-9]\d*)+)，请核对后取消多余任务$/.exec(message)
  const tasks = conflict ? conflict[1].split('、#').map(Number) : []
  const task = Number(/^任务 #([1-9]\d*) /.exec(message)?.[1])
  return {
    id,
    task: Number.isSafeInteger(task) ? task : undefined,
    conflicts: tasks.every(Number.isSafeInteger) ? tasks : [],
  }
}

/**
 * 新服务的文案可独立变化，缺失或无效的关联对象不会从文案猜测。
 * @param item 单条结构化告警。
 * @param known 当前快照内可以定位的渠道。
 * @returns 已核对的关联对象。
 */
export function structuredTarget(item: MonitorAlert, known: Set<number>) {
  const { channelId, jobId, taskIds, sourceId } = item
  const id = isPositiveInt(channelId) && known.has(channelId) ? channelId : undefined
  const tasks = taskIds?.every(isPositiveInt) ? taskIds : []
  return {
    id,
    task: !id && tasks.length === 1 ? tasks[0] : undefined,
    conflicts: id ? tasks : [],
    source: id && isPositiveInt(sourceId) ? sourceId : undefined,
    job: isPositiveInt(jobId) ? jobId : undefined,
  }
}

/**
 * 在完整监控快照上筛选。待核对包括明确的异常信号，普通排队、内容退避和到期预览不单独触发。
 * @param channels 当前监控返回的所有渠道。
 * @param params 渠道条件与独立页码。
 * @param alerted 服务端告警明确指向的渠道。
 * @returns 当前页及分页依据，刷新删减结果时回落至实际末页。
 */
export function channelPage(
  channels: ChannelHealth[],
  params: URLSearchParams,
  alerted: Set<number>,
) {
  const name = (params.get('channel') ?? '').trim().toLowerCase()
  const scope = params.get('scope')
  const rows = channels.filter((c) => {
    if (name.startsWith('#') ? name !== '#' + c.channelId : !c.name.toLowerCase().includes(name))
      return false
    if (scope === 'pending') return c.pendingDetails > 0
    if (scope === 'expired') return c.expiredSources > 0
    if (scope !== 'attention') return true
    return (
      alerted.has(c.channelId) ||
      c.stale ||
      c.noNewData ||
      c.repeatedFailure ||
      c.inactiveTaskId ||
      c.abandonedTaskId ||
      c.blockedDetails ||
      c.isolatedDetails ||
      c.invalidFailureCountDetails ||
      c.invalidRetryDetails ||
      c.unlisted ||
      c.scanCapped ||
      c.latestTaskStatus === 'run_failed' ||
      c.latestTaskStatus === 'push_failed'
    )
  })
  const requested = positiveInt(params.get('channelPage')) ?? 1
  const pageSize = 10
  const page = Math.min(requested, Math.ceil(rows.length / pageSize) || 1)
  return {
    page,
    pageSize,
    total: rows.length,
    items: rows.slice((page - 1) * pageSize, page * pageSize),
  }
}

/** 结构化告警优先。级别筛选只作用于展示，渠道诊断始终使用完整的关联集合。 */
export function operationAlerts(data?: Operations) {
  const known = new Set(data?.channels.map((c) => c.channelId))
  return (
    data?.alertItems?.map((item) => ({ ...item, ...structuredTarget(item, known) })) ??
    data?.alerts.map((message) => ({
      key: message,
      message,
      severity: '',
      source: undefined,
      job: undefined,
      ...alertTarget(message, known),
    })) ??
    []
  )
}

/** 仅替换作业条件，保留诊断范围和重放预填编号。筛选变化时回到第一页。 */
export function jobParams(params: URLSearchParams, values: Record<string, string>) {
  const next = new URLSearchParams(params)
  for (const key of ['id', 'kind', 'status', 'page']) next.delete(key)
  for (const [key, value] of Object.entries(values)) next.set(key, value)
  return next
}
