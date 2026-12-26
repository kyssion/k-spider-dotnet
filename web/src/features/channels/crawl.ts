import presets from './news-presets.json'

/** 对应任务快照 v1 的公开采集参数。缺省的限制由服务端补全。 */
export interface CrawlRule {
  list_url: string
  item_path: string
  link_path: string
  detail_path: string
  link_attribute?: string
  detail_host?: string
  page_url?: string
  max_pages?: number
  batch_limit?: number
  /** 只用于跳过重复的规则，省略时沿用原批量。 */
  discovery_limit?: number
  timeout_seconds?: number
  interval_ms?: number
}

/** 方案切换只重置预算输入框，保留已编辑的解析规则。 */
export interface TrackingBudget {
  batch: number
  discovery?: number
  revision: number
}

/** 统计局同栏稿件仍由专用适配器校验链接和生成历史去重键。 */
export const statsPreset: CrawlRule = {
  list_url: 'https://www.stats.gov.cn/sj/zxfb/',
  item_path: 'div.list-content ul li',
  link_path: 'a',
  link_attribute: 'href',
  detail_path: 'div.trs_editor_view',
}

/** 只拆顶层键。按原文截取其他值，避免 JSON.stringify 把 64 位业务 ID 转成近似数。 */
export function splitExtra(raw: string): { rule?: CrawlRule; extra: string } {
  try {
    const rule = JSON.parse(raw)?.crawl
    if (!rule || typeof rule !== 'object' || Array.isArray(rule)) return { extra: raw }
    // 历史规则可能来自其他版本。无法无损编辑时保留原文，避免表单覆盖未识别键。
    const textKeys = [
      'list_url',
      'item_path',
      'link_path',
      'detail_path',
      'link_attribute',
      'detail_host',
      'page_url',
    ]
    const numericKeys = [
      'max_pages',
      'batch_limit',
      'discovery_limit',
      'timeout_seconds',
      'interval_ms',
    ]
    if (
      Object.entries(rule).some(([key, value]) =>
        textKeys.includes(key)
          ? typeof value !== 'string'
          : !numericKeys.includes(key) || !Number.isSafeInteger(value),
      )
    )
      return { extra: raw }
    const siblings: string[] = []
    let depth = 0
    let begin = 0
    for (const token of raw.matchAll(/"(?:\\.|[^"\\])*"|[[\]{},]/g)) {
      const char = token[0]
      if (char.startsWith('"')) continue
      if (char === '{' || char === '[') {
        if (depth++ === 0) begin = token.index + 1
        continue
      }
      if (depth === 1 && (char === ',' || char === '}')) {
        const entry = raw.slice(begin, token.index)
        if (!Object.hasOwn(JSON.parse('{' + entry + '}'), 'crawl')) siblings.push(entry)
        begin = token.index + 1
      }
      if (char !== ',') depth--
    }
    return { rule, extra: '{' + siblings.join(',') + '}' }
  } catch {
    // 无效的历史扩展留在原文区，便于用户修正。
    return { extra: raw }
  }
}

/** 快讯只按完整窗口写入，禁止套用会截断一页的普通试采方案。 */
export function flashPreset(source: string) {
  return [presets.glh, presets.thsFlash].find((preset) => preset.source === source)
}

/** 列表和详情格式可混用。首次选择时优先配套同种格式，避免误选列表即全文。 */
export function defaultDetail(source: string) {
  // 专用能力必须成对使用，通用 JSON 列表仍允许选择 HTML 详情。
  if (!source.startsWith('web.')) {
    const known = Object.values(presets).find((item) => item.source === source)
    if (known) return known.detail
  }
  return ['stats.zxfb.list', 'web.html.list', 'web.json.list'].includes(source)
    ? source.replace(/\.list$/, '.detail')
    : ''
}

/** 除表单管理的 crawl 外，扩展字段保持原文。无规则的旧渠道继续省略该键。 */
export function mergeExtra(raw: string, data: FormData): string {
  let extra: unknown
  try {
    extra = JSON.parse(raw)
  } catch {
    throw new Error('扩展参数不是有效的 JSON')
  }
  if (!extra || typeof extra !== 'object' || Array.isArray(extra))
    throw new Error('扩展参数必须是 JSON 对象')
  if (Object.hasOwn(extra, 'crawl')) throw new Error('请在采集规则中配置 crawl，避免重复填写')
  if (!data.has('list_url')) return raw
  const field = (key: string) => String(data.get(key) ?? '').trim()
  const pages = Number(field('max_pages'))
  const pageUrl = field('page_url')
  if (pages > 1 && pageUrl.split('{page}').length !== 2)
    throw new Error('分页地址需要且仅允许一个 {page} 占位符')
  const discovery = field('discovery_limit')
  const rule: CrawlRule = {
    list_url: field('list_url'),
    item_path: field('item_path'),
    link_path: field('link_path'),
    detail_path: field('detail_path'),
    link_attribute: field('link_attribute') || undefined,
    detail_host: field('detail_host') || undefined,
    page_url: pages > 1 ? pageUrl : undefined,
    max_pages: pages,
    batch_limit: Number(field('batch_limit')) || undefined,
    discovery_limit: discovery ? Number(discovery) : undefined,
    interval_ms: Number(field('interval_ms')),
    timeout_seconds: Number(field('timeout_seconds')),
  }
  return (
    raw.slice(0, -1) +
    (Object.keys(extra).length ? ',' : '') +
    '"crawl":' +
    JSON.stringify(rule) +
    '}'
  )
}
