/** 展示原始日历和时区，不按浏览器本地时间推算触发点。 */
type Schedule = {
  enabled?: unknown
  interval_seconds?: unknown
  cron?: unknown
  timezone?: unknown
}

/** 把间隔秒数格式化为人类可读节奏；非法或非正数返回 null。 */
function formatInterval(seconds: number): string | null {
  if (!Number.isFinite(seconds) || seconds <= 0) {
    return null
  }
  if (seconds % 3600 === 0) {
    return `每 ${seconds / 3600} 小时`
  }
  if (seconds % 60 === 0) {
    return `每 ${seconds / 60} 分钟`
  }
  return `每 ${seconds} 秒`
}

/**
 * 生成渠道列表的 schedule 摘要文案。
 * @param scheduleJson 渠道 schedule 原始 JSON 文本。
 * @returns 摘要：停用 / 日历 / 每 N 时间 / 未知调度 / 无效 JSON。
 */
export function scheduleSummary(scheduleJson: string): string {
  let parsed: Schedule | null
  try {
    parsed = JSON.parse(scheduleJson) as Schedule
  } catch {
    return '无效 JSON'
  }
  // JSON 的 null 是合法文本但不含调度配置，不能影响整张表或详情页。
  if (parsed === null) {
    return '未知调度'
  }
  if (parsed.enabled === false) {
    return '已停用'
  }
  if (
    typeof parsed.cron === 'string' &&
    typeof parsed.timezone === 'string' &&
    parsed.interval_seconds === undefined
  ) {
    return parsed.cron + ' · ' + parsed.timezone
  }
  if (typeof parsed.interval_seconds === 'number') {
    const interval = formatInterval(parsed.interval_seconds)
    if (interval) {
      return interval
    }
  }
  return '未知调度'
}
