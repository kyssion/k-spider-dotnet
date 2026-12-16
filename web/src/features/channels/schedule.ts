/**
 * 渠道 schedule 展示摘要。
 *
 * 当前调度实现只支持 enabled + interval_seconds（见 admin.md）；
 * cron / 时区语义定稿后在此扩展，页面不直接解析 JSON。
 */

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
 * @returns 摘要：停用 / 每 N 时间 / 未知调度 / 无效 JSON。
 */
export function scheduleSummary(scheduleJson: string): string {
  let parsed: { enabled?: unknown; interval_seconds?: unknown } | null
  try {
    parsed = JSON.parse(scheduleJson) as { enabled?: unknown; interval_seconds?: unknown }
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
  if (typeof parsed.interval_seconds === 'number') {
    const interval = formatInterval(parsed.interval_seconds)
    if (interval) {
      return interval
    }
  }
  return '未知调度'
}
