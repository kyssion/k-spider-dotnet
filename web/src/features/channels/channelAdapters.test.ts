import { expect, it } from 'vitest'
import { adapterChoices } from './channelAdapters'

const html = { code: 'web.html.detail', type: 'detail', name: '网页', description: '正文选择器' }
const json = { code: 'web.json.detail', type: 'detail', name: '接口', description: '正文路径' }

it.each([
  ['web.json.list', json, html],
  ['web.html.list', html, json],
] as const)('%s 优先同格式，保留目录顺序和手选结果', (source, preferred, other) => {
  const list = { code: source, type: 'source', name: '列表' }
  const catalog = adapterChoices([list, other, preferred])
  expect(catalog.pair(source)).toMatchObject({
    required: true,
    compatible: [other, preferred],
    detail: preferred.code,
    detailHelp: preferred.description,
  })
  expect(catalog.pair(source, other.code)).toMatchObject({
    detail: other.code,
    detailHelp: other.description,
  })
  expect(adapterChoices([list, other]).pair(source).detail).toBe(other.code)
})

it('缺少快讯详情时不提供预设，也不回退到通用详情或同码列表', () => {
  const list = { code: 'glh.live.list', type: 'source', name: '快讯' }
  const wrongRole = { code: 'glh.live.detail', type: 'source', name: '同码列表' }
  const catalog = adapterChoices([list, wrongRole, html, json])
  expect(catalog.available).toEqual([])
  expect(catalog.pair(list.code)).toMatchObject({ required: true, compatible: [], detail: '' })
})

it('历史来源允许沿用列表或保留未登记详情，不将原编码加入其他渠道的候选', () => {
  const catalog = adapterChoices([html])
  expect(catalog.pair('old', 'old-detail')).toMatchObject({
    required: false,
    compatible: [html],
    detail: 'old-detail',
  })
  expect(catalog.pair('old', '').detail).toBe('')
  expect(catalog.pair('web.json.list').compatible).toEqual([html])
})
