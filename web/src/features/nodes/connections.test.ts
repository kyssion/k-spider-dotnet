import { expect, it } from 'vitest'
import type { AdapterCatalog, AdapterItem } from '../../api/endpoints/channels'
import { connectionRows } from './connections'

const load = { nodeId: 'first', runningTasks: 0, maxInFlight: 4, lastSeen: '2026-12-31T01:00:00Z' }
const capability = { nodeId: 'first', executionVersion: 1, allowedHosts: ['feed.example.org'] }

/** 目录顺序与连接顺序无关，列表和详情也可能只在部分节点上同时可用。 */
function adapter(code: string, supportingNodeIds: string[]): AdapterItem {
  return {
    code,
    name: code,
    type: code.endsWith('.list') ? 'source' : 'detail',
    parserCode: 'feed',
    updateTime: load.lastSeen,
    channels: [],
    supportingNodeIds,
  }
}

const catalog: AdapterCatalog = {
  onlineCount: 2,
  reportedCount: 1,
  nodeLoads: [{ ...load, nodeId: 'second', runningTasks: 6 }, load],
  executionNodes: [capability],
  items: [
    adapter('feed.list', ['first']),
    adapter('unused.detail', []),
    adapter('feed.detail', ['first']),
  ],
}

it('按负载快照次序展示连接，只有同编号才关联版本、域名与匹配编码', () => {
  expect(connectionRows(catalog)).toEqual([
    { nodeId: 'second', load: catalog.nodeLoads![0], capability: undefined, codes: undefined },
    { nodeId: 'first', load, capability, codes: ['feed.list', 'feed.detail'] },
  ])
})

it('旧版目录未提供负载时只展示上报能力的连接，零负载与未知负载不同', () => {
  expect(connectionRows({ ...catalog, nodeLoads: undefined })).toEqual([
    { nodeId: 'first', load: undefined, capability, codes: ['feed.list', 'feed.detail'] },
  ])
  expect(connectionRows({ ...catalog, nodeLoads: [] })).toEqual([])
})

it('刷新缺失能力时不沿用之前的版本或编码，明确空域名仍保留', () => {
  const current = { ...capability, allowedHosts: [] }
  const rows = connectionRows({ ...catalog, executionNodes: [current] })
  expect(rows[1].capability?.allowedHosts).toEqual([])
  const refreshed = connectionRows({ ...catalog, executionNodes: undefined, items: [] })
  expect(refreshed[1].capability).toBeUndefined()
  expect(refreshed[1].codes).toBeUndefined()
  expect(rows[1].codes).toEqual(['feed.list', 'feed.detail'])
})
