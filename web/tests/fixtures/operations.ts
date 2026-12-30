/** 仅共享固定响应。请求记录、故障注入和路由拦截均由用例自己创建。 */
export const updatedAt = '2026-12-23T09:00:00Z'
/** 文章、资源和详情使用不同编号，便于发现写错操作对象。 */
export const article = {
  id: 4,
  channelId: 2,
  sourceId: 8,
  detailId: 12,
  channelName: '测试频道',
  title: '产业动态',
  status: 'success',
  inputState: 'current',
  updatedAt,
  sourceUrl: 'https://www.stats.gov.cn/',
}
/** 默认监控响应，各场景通过展开覆盖所需字段。 */
export const metrics = {
  onlineNodes: 1,
  pending: 2,
  failedArticles: 0,
  queuedJobs: 0,
  waitingArticles: 1,
  unsupportedDetails: 0,
  pausedJobs: 0,
  retryingJobs: 0,
  oldestQueuedAt: null,
  lastCycleAt: updatedAt,
  alerts: ['渠道 2 数据长时间未更新'],
  channels: [
    {
      channelId: 2,
      name: '测试频道',
      retentionDays: 30,
      expiredSources: 2,
      affectedDetails: 5,
      affectedArticles: 3,
      lastSourceAt: updatedAt,
      lastAttemptAt: updatedAt,
      lastSuccessfulRoundAt: updatedAt,
      stale: true,
      inactiveTaskId: 28,
    },
  ],
}
