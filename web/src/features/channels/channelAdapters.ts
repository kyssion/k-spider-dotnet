import type { AdapterOption } from '../../api/endpoints/channels'
import presets from './news-presets.json'

// 编辑器和预设按钮使用同一份有序清单，目录刷新时只过滤仍可用的配对。
const news = Object.values(presets)

/** 配对校验按编码查找，选择框和预设按钮仍保留各自原有顺序。 */
export function adapterChoices(adapters: AdapterOption[]) {
  const sources = adapters.filter((adapter) => adapter.type === 'source')
  const details = adapters.filter((adapter) => adapter.type === 'detail')
  // 说明与可用性共用按角色建立的索引，不把同码的另一端当作已登记。
  const sourceCodes = new Map(sources.map((a) => [a.code, a.description]))
  const detailCodes = new Map(details.map((a) => [a.code, a.description]))
  const available = news.filter(
    (preset) => sourceCodes.has(preset.source) && detailCodes.has(preset.detail),
  )
  /** 浏览器会自动展示第一项。默认值必须来自实际目录，避免正文提示和能力预览采用缺失的编码。 */
  function pair(source: string, selected?: string) {
    const allowed = allowedDetails(source)
    const detail = selected ?? allowed?.find((code) => detailCodes.has(code)) ?? ''
    return {
      required: !!allowed,
      compatible: allowed ? details.filter(({ code }) => allowed.includes(code)) : details,
      detail,
      sourceHelp: sourceCodes.get(source),
      detailHelp: detailCodes.get(detail),
    }
  }

  return { sources, available, pair }
}

/** 快讯只按完整窗口写入，禁止套用会截断一页的普通试采方案。 */
export function flashPreset(source: string) {
  return [presets.glh, presets.thsFlash].find((preset) => preset.source === source)
}

/** 第一项是手选列表后的默认详情。通用来源允许混合格式，专用来源只接受预设配对。 */
function allowedDetails(source: string) {
  if (source === 'web.html.list') return ['web.html.detail', 'web.json.detail']
  if (source === 'web.json.list') return ['web.json.detail', 'web.html.detail']
  if (source === 'stats.zxfb.list') return ['stats.zxfb.detail']
  const preset = news.find((entry) => entry.source === source)
  // 未登记的旧来源保留完整目录，并允许沿用列表编码。
  return preset ? [preset.detail] : undefined
}
