import { Link } from 'react-router-dom'
import type { ChannelHealth } from '../../api/endpoints/operations'
import { StatusBadge } from '../../components/data/StatusBadge'
import { type DataTableColumn, TableTime } from '../../components/data/DataTable'
import { Badge } from '../../components/ui/Badge'
import { isPositiveInt } from '../../lib/listParams'

// 旧报告按原有页码和完成标记展示，未知提交需要先核对入库结果。
const listStopLabels = {
  completed: '列表完成',
  scan_limit: '扫描触顶',
  read_error: '读取失败',
  parse_error: '解析失败',
  write_error: '写入已回滚',
  unknown: '写入结果待核对',
}

/** 任务定位只使用已确认的编号，复核入口可附带状态。
 * @param id 调度记录编号。
 * @param label 可选的告警或复核文案。
 * @returns 指向任务详情的入口。
 */
function taskLink(id: number, label = '任务 #' + id) {
  if (!isPositiveInt(id)) return '任务编号无效'
  return (
    <Link className="panel-link" to={'/tasks?task=' + id}>
      {label}
    </Link>
  )
}

// 时间字段与标签成对维护，防止调整展示顺序时错配。
const times = [
  ['lastAttemptAt', '最近尝试'],
  ['lastSuccessfulRoundAt', '最近成功轮次'],
  ['lastSourceAt', '最近资源'],
  ['lastSuccessAt', '最近成功详情'],
  ['lastAddedAt', '最近新增详情'],
] as const

/** 最近一次采集产出可早于最近任务。没有报告时不能把空计数解释为本轮零产出。 */
function production(c: ChannelHealth) {
  if (!c.reportTaskId) return '—'
  const reason = c.listStopReason && listStopLabels[c.listStopReason]
  return (
    <div className="space-y-1">
      {taskLink(c.reportTaskId)}
      {typeof c.completedPages === 'number' && (
        <p>
          本次已完成 {c.completedPages} 页 ·{' '}
          {typeof c.failedPage === 'number' ? (
            <Badge tone="warning">
              第 {c.failedPage} 页{reason || '失败'}
            </Badge>
          ) : (
            reason || (c.listComplete ? '列表完成' : '列表未完成')
          )}
        </p>
      )}
      <p>
        发现 {c.discovered} · 去重后 {c.uniqueLinks} · 写入 {c.listed}
      </p>
      <div className="flex flex-wrap items-center gap-1">
        {c.unlisted > 0 ? (
          <Badge tone="warning">未保存 {c.unlisted}</Badge>
        ) : (
          <span>未保存 {c.unlisted ?? '—'}</span>
        )}
        {c.discoveryLimitStreak > 0 && (
          <Badge tone="warning">列表连续触顶 {c.discoveryLimitStreak} 轮</Badge>
        )}
        {c.scanCapped && <Badge tone="warning">已达扫描上限</Badge>}
      </div>
      <p>
        新增详情 {c.added} · 覆盖 {c.updated}
      </p>
    </div>
  )
}

/** 诊断表只展示当前行的快照。列与筛选条件无关，刷新或回退时可复用。 */
export const diagnosticColumns: DataTableColumn<ChannelHealth>[] = [
  {
    key: 'name',
    header: '渠道',
    slot: 'title',
    render: (c) => (
      <div className="space-y-1.5">
        <Link
          className="panel-link max-w-48 break-all whitespace-normal"
          to={'/channels/' + c.channelId}
        >
          {c.name} #{c.channelId}
        </Link>
        <div className="flex flex-wrap gap-2">
          <Link className="panel-link" to={'/raw-data?channelId=' + c.channelId}>
            浏览资源
          </Link>
          <Link className="panel-link" to={'/articles?channelId=' + c.channelId}>
            查看文章
          </Link>
        </div>
        <div className="flex flex-wrap gap-1">
          {c.repeatedFailure && <Badge tone="danger">连续采集失败</Badge>}
          {c.stale && <Badge tone="warning">已过期</Badge>}
          {c.noNewData && !c.stale && <Badge tone="warning">长期无新增</Badge>}
        </div>
        {c.inactiveTaskId && <p>{taskLink(c.inactiveTaskId, '无进展 #' + c.inactiveTaskId)}</p>}
        {c.abandonedTaskId && <p>{taskLink(c.abandonedTaskId, '已放弃 #' + c.abandonedTaskId)}</p>}
      </div>
    ),
  },
  {
    key: 'latest',
    header: '最近任务',
    render: (c) =>
      c.latestTaskId ? (
        <div className="space-y-1">
          {taskLink(c.latestTaskId)}{' '}
          {c.latestTaskStatus && <StatusBadge kind="task" status={c.latestTaskStatus} />}
          {c.latestTaskAt && (
            <p>
              <TableTime value={c.latestTaskAt} absolute />
            </p>
          )}
          {c.latestTaskError && (
            <p className="max-w-48 break-all whitespace-normal">{c.latestTaskError}</p>
          )}
        </div>
      ) : (
        '—'
      ),
  },
  {
    key: 'production',
    header: '最近采集产出',
    render: production,
  },
  {
    key: 'backfill',
    header: '待回填',
    render: (c) => (
      <div>
        {c.pendingDetails ?? '—'}
        {c.oldestPendingAt && (
          <p>
            最早待办 <TableTime value={c.oldestPendingAt} absolute />
          </p>
        )}
        {[
          ['重试时间', c.invalidRetryDetails, c.invalidRetrySourceId],
          ['失败计数', c.invalidFailureCountDetails, c.invalidFailureCountSourceId],
        ].map(([name, count, id]) =>
          count ? (
            <p key={name}>
              {isPositiveInt(id) ? (
                <Link
                  className="panel-link"
                  to={'/raw-data/sources/' + id + '?channelId=' + c.channelId}
                >
                  {name}异常 {count} 条 · 资源 #{id}
                </Link>
              ) : (
                name + '异常 ' + count + ' 条'
              )}
            </p>
          ) : null,
        )}
        {!!c.retryingDetails && <p>内容退避 {c.retryingDetails}</p>}
        {!!c.isolatedDetails && <p>存储隔离 {c.isolatedDetails}</p>}
        {c.blockedDetails > 0 && <Badge tone="warning">等待兼容节点 {c.blockedDetails}</Badge>}
      </div>
    ),
  },
  {
    key: 'times',
    header: '采集时间',
    render: (c) => (
      <div>
        {times.map(([key, label]) => (
          <p key={key}>
            {label} {c[key] ? <TableTime value={c[key]} /> : '—'}
          </p>
        ))}
      </div>
    ),
  },
  {
    key: 'retention',
    header: '保留期',
    render: (c) => (
      <div>
        {c.retentionDays ? c.retentionDays + ' 天' : '永久'}
        <p>到期资源 {c.expiredSources}</p>
        <p>
          <span>相关详情</span> {c.affectedDetails}
        </p>
        <p>相关文章 {c.affectedArticles}</p>
      </div>
    ),
  },
]
