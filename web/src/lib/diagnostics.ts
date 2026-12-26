/**
 * 从其他页面或当前告警定位单个渠道，清除其他渠道条件，保留同页作业筛选和预填值。
 * @param id 已核对的渠道编号。
 * @param current 当前运行保障页的参数。
 * @returns 可直接分享的渠道排查地址。
 */
export function diagnosisPath(id: number, current?: URLSearchParams) {
  const params = new URLSearchParams(current)
  params.delete('scope')
  params.delete('channelPage')
  params.set('channel', '#' + id)
  return '/operations?' + params + '#diagnostics'
}

/**
 * 任务包只提供关联入口，不能从未知结构、截断编号或错误文本猜测渠道。
 * @param json 持久任务包原文。
 * @returns 可确认的渠道编号，其他情况不显示链接。
 */
export function taskChannel(json: string): number | undefined {
  try {
    const id = JSON.parse(json)?.channel_id
    if (Number.isSafeInteger(id) && id > 0) return id
  } catch {
    // 老数据可能不是有效 JSON，详情页仍可查看原文。
  }
}

/**
 * 节点任务由管理端查询，允许定位没有持久镜像的在线连接。
 * @param id 当前任务或节点目录给出的节点标识。
 * @returns 限定节点的任务列表地址。
 */
export function nodeTasksPath(id: string) {
  return '/tasks?nodeId=' + encodeURIComponent(id)
}
