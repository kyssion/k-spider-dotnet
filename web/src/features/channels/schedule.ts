/** 展示原始日历和时区，不按浏览器本地时间推算触发点。 */
type Schedule = {
  enabled?: unknown
  interval_seconds?: unknown
  cron?: unknown
  timezone?: unknown
}

/** 语法错误与合法的非对象值在列表中有不同提示，编辑时都需要确认替换。 */
function parseSchedule(json: string): Schedule | null | undefined {
  try {
    const value: unknown = JSON.parse(json)
    return value !== null && typeof value === 'object' && !Array.isArray(value) ? value : null
  } catch {
    return undefined
  }
}

/** 只有表单能无损表示的字段组合才允许直接保存，避免覆盖新版本写入的未知字段。 */
export interface ScheduleDefaults {
  enabled: boolean
  requiresConfirmation: boolean
  cron?: string
  timezone?: string
  interval?: number
}

/**
 * 从历史配置读取表单初值。空对象按停用处理，无法识别的配置不自动启用。
 * @param json 保存时的原始调度配置。
 * @returns 可回填的值和是否需要人工确认替换。
 */
export function scheduleDefaults(json: string): ScheduleDefaults {
  const value = parseSchedule(json)
  const unsupported = { enabled: false, requiresConfirmation: true }
  if (!value || (value.enabled !== undefined && typeof value.enabled !== 'boolean')) {
    return unsupported
  }
  const enabled = value.enabled === true
  const keys = Object.keys(value)
  if (
    typeof value.cron === 'string' &&
    typeof value.timezone === 'string' &&
    keys.every((key) => key === 'enabled' || key === 'cron' || key === 'timezone')
  ) {
    return { enabled, cron: value.cron, timezone: value.timezone, requiresConfirmation: false }
  }
  const interval = value.interval_seconds
  if (
    keys.every((key) => key === 'enabled' || key === 'interval_seconds') &&
    (interval === undefined ||
      (typeof interval === 'number' && Number.isInteger(interval) && interval > 0))
  ) {
    return { enabled, interval, requiresConfirmation: false }
  }
  return unsupported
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
  // 只读摘要允许识别部分字段，不能据此判断表单能否安全覆盖原配置。
  const parsed = parseSchedule(scheduleJson)
  if (parsed === undefined) {
    return '无效 JSON'
  }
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
