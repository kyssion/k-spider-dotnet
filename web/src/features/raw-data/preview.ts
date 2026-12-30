import { prettyJson } from '../../lib/format'

/** 预览限制只影响渲染和缩进，下载始终使用完整字节。 */
const LIMIT = 64 * 1024

/** 单次只渲染有限长度。分段不能拆开 UTF-16 代理对，否则相邻页各丢失半个字符。 */
function splitText(text: string) {
  const segments: string[] = []
  for (let start = 0; start < text.length;) {
    let end = Math.min(start + LIMIT, text.length)
    const last = text.charCodeAt(end - 1)
    if (last >= 0xd800 && last <= 0xdbff) end--
    segments.push(text.slice(start, end))
    start = end
  }
  return segments
}

/** 严格解码，拒绝用替换字符掩盖二进制或错误编码。 */
export function decodePayload(base64: string) {
  const bytes = Uint8Array.from(atob(base64), (ch) => ch.charCodeAt(0))
  try {
    const text = new TextDecoder('utf-8', { fatal: true, ignoreBOM: true }).decode(bytes)
    if (text.includes('\0')) throw new Error('包含二进制数据')
    const segments = splitText(text)
    const formatted = bytes.length <= LIMIT ? prettyJson(text) : undefined
    return {
      bytes,
      text,
      segments,
      preview: segments[0] ?? '',
      formatted: formatted && formatted.length <= LIMIT ? formatted : undefined,
      truncated: text.length > LIMIT,
    }
  } catch {
    const preview = Array.from(
      bytes.subarray(0, 1024),
      (b, i) => b.toString(16).padStart(2, '0') + (i % 16 === 15 ? '\n' : ' '),
    ).join('')
    return { bytes, preview, truncated: bytes.length > 1024 }
  }
}
