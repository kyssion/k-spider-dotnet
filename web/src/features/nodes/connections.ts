import type { AdapterCatalog } from '../../api/endpoints/channels'

/**
 * 按当前连接次序关联同一快照的能力与适配器，不从持久镜像推测在线状态。
 * 旧版目录没有负载时才回退到已上报能力的节点，空负载数组表示明确没有连接。
 */
export function connectionRows({ nodeLoads, executionNodes, items }: AdapterCatalog) {
  const capabilities = new Map(executionNodes?.map((node) => [node.nodeId, node]))
  const adapters = new Map<string, string[]>()
  // 目录响应不完整时仍可检查连接，不能沿用上次的适配器匹配。
  for (const item of items ?? []) {
    for (const id of item.supportingNodeIds ?? []) {
      const codes = adapters.get(id) ?? []
      codes.push(item.code)
      adapters.set(id, codes)
    }
  }
  return (nodeLoads ?? executionNodes ?? []).map((node) => ({
    nodeId: node.nodeId,
    load: 'runningTasks' in node ? node : undefined,
    capability: capabilities.get(node.nodeId),
    codes: adapters.get(node.nodeId),
  }))
}
