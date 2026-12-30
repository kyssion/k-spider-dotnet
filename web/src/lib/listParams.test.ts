import { describe, expect, it } from 'vitest'
import { listParams, positiveInt } from './listParams'

describe('列表地址', () => {
  it('只在改筛选时重置页码，保留抽屉定位和回退所需的原地址', () => {
    const current = new URLSearchParams('page=3&status=running&task=7')
    const filtered = listParams(current, 'nodeId', 'a')
    expect(filtered.toString()).toBe('status=running&task=7&nodeId=a')
    expect(listParams(filtered, 'page', '2').toString()).toBe(
      'status=running&task=7&nodeId=a&page=2',
    )
    expect(current.toString()).toBe('page=3&status=running&task=7')
  })

  it.each([null, ''])('清除分类 %s 时保留状态', (value) => {
    const params = new URLSearchParams('page=2&category=4&status=paused')
    expect(listParams(params, 'category', value).toString()).toBe('status=paused')
  })

  it('缺失、非正整数或超过安全范围时不使用转换后的编号', () => {
    for (const value of [
      undefined,
      null,
      '',
      '0',
      '-1',
      '1.5',
      '1.0000000000000001',
      '1e2',
      '0xf',
      'NaN',
      '9007199254740993',
    ]) {
      expect(positiveInt(value)).toBeUndefined()
    }
    expect(positiveInt('1')).toBe(1)
    expect(positiveInt('9007199254740991')).toBe(Number.MAX_SAFE_INTEGER)
  })
})
