import { describe, expect, it } from 'vitest'
import { formatBytes, formatJson, formatNumber, truncate } from './format'

describe('format', () => {
  it('配置以缩进 JSON 展示，无法解析时保留完整原文', () => {
    expect(formatJson('{"enabled":false}')).toBe('{\n  "enabled": false\n}')
    expect(formatJson('{"source":')).toBe('{"source":')
    expect(formatJson('{"id":9007199254740993,"id":1.0000000000000001}')).toBe(
      '{\n  "id": 9007199254740993,\n  "id": 1.0000000000000001\n}',
    )
  })

  it('formats numbers and bytes', () => {
    expect(formatNumber(1200)).toBe('1,200')
    expect(formatBytes(12)).toBe('12 B')
    expect(formatBytes(2048)).toBe('2.0 KB')
  })

  it('truncates long strings', () => {
    expect(truncate('abcdef', 3)).toBe('abc…')
    expect(truncate('abc', 3)).toBe('abc')
  })
})
