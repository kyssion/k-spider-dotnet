/**
 * 计数使用中文千分位，保证控制台表格可读性。
 * @param value 非负计数。
 * @returns 千分位字符串。
 */
export function formatNumber(value: number): string {
  return new Intl.NumberFormat('zh-CN').format(value)
}

/**
 * 原文、任务快照和渠道配置共用无损缩进，仅调整结构空白。重新序列化会舍入长整数并丢失重复键。
 * @param text 未重编码的 JSON 文本。
 * @returns 对象或数组的缩进结果，非法、过深或非复合内容交给调用方展示原文。
 */
export function prettyJson(text: string) {
  if (!/^\s*[[{]/.test(text)) return
  try {
    JSON.parse(text)
    let level = 0
    const line = () => '\n' + '  '.repeat(level)
    return text.replace(/"(?:\\.|[^"\\])*"|\s+|[[\]{},:]/g, (part) => {
      if (part.startsWith('"')) return part
      if (part === '[' || part === '{') {
        if (++level > 32) throw new Error('嵌套过深')
        return part + line()
      }
      if (part === ']' || part === '}') {
        level--
        return line() + part
      }
      if (part === ',') return ',' + line()
      return part === ':' ? ': ' : ''
    })
  } catch {
    return undefined
  }
}

/**
 * 排障界面始终保留无法安全缩进的完整内容。
 * @param value 接口返回的原文。
 * @returns 缩进后的 JSON 或原文。
 */
export function formatJson(value: string): string {
  return prettyJson(value) ?? value
}

/**
 * 原始载荷大小按 B/KB/MB 展示；用于判断列表是否过大。
 * @param value 字节数。
 * @returns 带单位的可读大小。
 */
export function formatBytes(value: number): string {
  if (value < 1024) {
    return `${value} B`
  }
  if (value < 1024 * 1024) {
    return `${(value / 1024).toFixed(1)} KB`
  }
  return `${(value / 1024 / 1024).toFixed(1)} MB`
}

/**
 * 截断长文本。
 *
 * 只用于展示（任务包 JSON、错误信息）；不改变服务端原始值。
 * @param value 原始文本。
 * @param max 最大保留字符数。
 * @returns 截断后的文本；未超长时原样返回。
 */
export function truncate(value: string, max = 80): string {
  return value.length <= max ? value : `${value.slice(0, max)}…`
}
