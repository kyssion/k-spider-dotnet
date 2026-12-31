import { describe, expect, it } from 'vitest'
import { filterId, listParams, patchParams, positiveInt } from './listParams'

describe('列表地址', () => {
  it('查询编号区分缺省、可选中的编号和只允许原文转发的长整数', () => {
    const read = (search: string) => filterId(new URLSearchParams(search), 'id')
    expect(read('')).toBeUndefined()
    expect(read('id=002')).toBe(2)
    expect(read('id=9007199254740991')).toBe(Number.MAX_SAFE_INTEGER)
    expect(read('id=9007199254740993')).toBe('9007199254740993')
    expect(read('id=9223372036854775807')).toBe('9223372036854775807')
    for (const value of [
      '',
      '0',
      '00',
      '-1',
      '2.00',
      '2e3',
      '0x1',
      '1&id=2',
      '9223372036854775808',
    ])
      expect(read('id=' + value)).toBeNull()
  })

  it('清空诊断条件保留作业页、多值与预填编号，重置作业不影响诊断页', () => {
    const current = new URLSearchParams(
      'page=4&kind=replay&channel=a&channelPage=2&detail=5&tag=A&tag=B',
    )
    expect(patchParams(current, { channel: '', channelPage: undefined }).toString()).toBe(
      'page=4&kind=replay&detail=5&tag=A&tag=B',
    )
    expect(patchParams(current, { page: 3 }, ['page', 'kind']).toString()).toBe(
      'channel=a&channelPage=2&detail=5&tag=A&tag=B&page=3',
    )
    expect(current.get('page')).toBe('4')
  })

  it('拼接请求保留零与否定条件，忽略未提供的筛选', () => {
    expect(patchParams(undefined, { after: 0, enabled: false, q: '', id: null }).toString()).toBe(
      'after=0&enabled=false',
    )
  })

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
