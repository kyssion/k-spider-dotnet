import { describe, it, expect } from 'vitest'
import { decodePayload } from './preview'

describe('原始载荷阅读', () => {
  it('JSON 缩进保留大整数、重复键、转义和原文', () => {
    const text = String.raw`{"id":9223372036854775807,"id":"a\":}b"}`
    const result = decodePayload(btoa(text))
    expect(result.formatted).toContain('  "id": 9223372036854775807,')
    expect(result.formatted).toContain(String.raw`"id": "a\":}b"`)
    expect(result.text).toBe(text)
  })
  it('无效 UTF-8 生成十六进制，字节可完整下载', () => {
    const result = decodePayload('/wA=')
    expect(result.text).toBeUndefined()
    expect(result.preview.trim()).toBe('ff 00')
    expect([...result.bytes]).toEqual([255, 0])
  })
  it('限制超长正文预览长度，原文不受影响', () => {
    const text = 'x'.repeat(70000)
    const result = decodePayload(btoa(text))
    expect(result.truncated).toBe(true)
    expect(result.preview.length).toBeLessThan(text.length)
    expect(result.text).toBe(text)
    expect(result.bytes.length).toBe(text.length)
  })
})

it('原文分段保留跨界的多字节字符', () => {
  const text = 'x'.repeat(65535) + '📈统计'
  const bytes = new TextEncoder().encode(text)
  const result = decodePayload(
    btoa(Array.from(bytes, (byte) => String.fromCharCode(byte)).join('')),
  )
  expect(result.segments).toEqual(['x'.repeat(65535), '📈统计'])
  expect(result.segments?.join('')).toBe(text)
})
