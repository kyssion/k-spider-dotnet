/** 渠道列表 mock：包含一个 active 渠道供暂停操作。 */
export const CHANNELS = {
  items: [
    {
      id: 1,
      categoryId: 2,
      channelName: '测试渠道',
      sourceAdapter: 'test.source',
      detailAdapter: 'test.detail',
      writeMode: 'overwrite',
      retentionDays: 30,
      status: 'active',
      scheduleJson: '{"enabled":true,"interval_seconds":60}',
      extraJson: '{}',
      createTime: '2026-11-01T00:00:00Z',
      updateTime: '2026-11-10T11:00:00Z',
    },
  ],
  page: 1,
  pageSize: 20,
  total: 1,
}

/** 分类树 mock：站点 → 模块两级。 */
export const CATEGORIES = [
  { id: 1, parentId: null, name: '测试站点', path: 'test', sortNo: 0, status: 'active' },
  { id: 2, parentId: 1, name: '测试模块', path: 'test/module', sortNo: 0, status: 'active' },
]

/** 任务 mock：一个 running 任务用于取消确认。 */
export const TASKS = {
  items: [
    {
      id: 1,
      nodeId: '11111111-1111-1111-1111-111111111111',
      taskType: 'channel_round',
      taskDetailJson: '{"channel_id":1}',
      status: 'running',
      extraJson: '{"fail_count":0}',
      createTime: '2026-11-10T11:00:00Z',
      updateTime: '2026-11-10T11:01:00Z',
    },
  ],
  page: 1,
  pageSize: 20,
  total: 1,
}
