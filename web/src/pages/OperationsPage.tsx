import { useState } from 'react'
import { Pagination } from '../components/data/Pagination'
import { Link, useSearchParams } from 'react-router-dom'
import { useOperations, useArticleJobs } from '../features/operations/queries'
import { ReplayPanel } from '../features/operations/ReplayPanel'
import { PageHeader } from '../components/layout/PageHeader'
import { DataTable, TableTime, TableToolbar } from '../components/data/DataTable'
import { RefreshButton } from '../components/ui/Button'
import { Card } from '../components/ui/Card'
import { Badge } from '../components/ui/Badge'
import { LoadingState } from '../components/feedback/LoadingState'
import { ErrorState } from '../components/feedback/ErrorState'

/** 监控与作业独立刷新，单侧异常仍可使用另一侧排查。 */
export default function OperationsPage() {
  const query = useOperations()
  const jobs = useArticleJobs()
  const [params] = useSearchParams()
  // 周期作业频繁刷新，限制每页行数，保留期预览始终可达。
  const [jobPage, setJobPage] = useState(1)
  const pageSize = 10
  const total = jobs.data?.length ?? 0
  const page = Math.min(jobPage, Math.max(1, Math.ceil(total / pageSize)))
  const initial = params.get('detail') ?? ''
  const data = query.data
  return (
    <div className="space-y-4 xl:space-y-5">
      <PageHeader
        title="运行保障"
        description="监测采集与加工进度，查看保留期影响"
        actions={
          <>
            <Link className="panel-link" to="/articles">
              浏览文章
            </Link>
            <RefreshButton
              busy={query.isFetching || jobs.isFetching}
              onClick={() => {
                void query.refetch()
                void jobs.refetch()
              }}
            />
          </>
        }
      />
      {query.isError ? (
        <ErrorState message={query.error.message} onRetry={() => void query.refetch()} />
      ) : !data ? (
        <LoadingState />
      ) : (
        <>
          <section aria-label="运行指标" className="grid grid-cols-2 gap-3 md:grid-cols-4 xl:gap-5">
            {[
              ['在线采集节点', data.onlineNodes],
              ['加工待办', data.pending ?? '—'],
              ['失败文章', data.failedArticles],
              ['待处理重放', data.queuedJobs],
            ].map(([name, value]) => (
              <Card key={name} className="p-4">
                <p className="text-sm text-muted-foreground">{name}</p>
                <p className="text-xl font-semibold">{value}</p>
              </Card>
            ))}
          </section>
          <Card>
            <div className="panel-head">
              <h2 className="panel-title">
                运行告警{' '}
                <Badge tone={data.alerts.length ? 'warning' : 'success'}>
                  {data.alerts.length ? data.alerts.length + ' 项' : '正常'}
                </Badge>
              </h2>
              <span className="text-sm text-muted-foreground">
                最近周期加工{' '}
                {data.lastCycleAt ? <TableTime value={data.lastCycleAt} absolute /> : '尚无记录'}
              </span>
            </div>
            {data.alerts.length > 0 && (
              <ul className="space-y-2 p-4 text-sm">
                {data.alerts.map((alert) => (
                  <li key={alert}>{alert}</li>
                ))}
              </ul>
            )}
            {data.failedArticles > 0 && (
              <div className="p-4">
                <Link className="panel-link" to="/articles?status=failed">
                  排查失败文章
                </Link>
              </div>
            )}
          </Card>
        </>
      )}
      <ReplayPanel key={initial} initial={initial} />
      <Card>
        <TableToolbar icon="clock" label="加工作业" total={jobs.data?.length} />
        {jobs.isError ? (
          <ErrorState message={jobs.error.message} onRetry={() => void jobs.refetch()} />
        ) : (
          <DataTable
            ariaLabel="加工作业"
            rows={jobs.data?.slice((page - 1) * pageSize, page * pageSize) ?? []}
            loading={jobs.isPending}
            rowKey={(job) => job.id}
            emptyTitle="尚无加工作业"
            columns={[
              {
                key: 'job',
                header: '作业',
                slot: 'title',
                render: (job) =>
                  job.kind === 'replay'
                    ? '重放 #' + job.id + ' · ' + job.fromId + ' – ' + job.toId
                    : '增量 #' + job.id,
              },
              {
                key: 'state',
                header: '状态',
                slot: 'status',
                render: (job) =>
                  job.status === 'queued' ? (
                    <Badge tone="running">等待处理</Badge>
                  ) : (
                    <Badge tone={job.failed ? 'warning' : 'success'}>
                      {job.failed ? '完成含失败' : '已完成'}
                    </Badge>
                  ),
              },
              { key: 'cursor', header: '最后详情', render: (job) => job.lastId || '—' },
              {
                key: 'counts',
                header: '成功 / 失败',
                render: (job) => job.succeeded + ' / ' + job.failed,
              },
              {
                key: 'time',
                header: '最近更新',
                slot: 'time',
                render: (job) => <TableTime value={job.updatedAt} />,
              },
            ]}
          />
        )}
        {!jobs.isError && total > pageSize && (
          <Pagination page={page} pageSize={pageSize} total={total} onPageChange={setJobPage} />
        )}
      </Card>
      {data && !query.isError && (
        <Card>
          <TableToolbar icon="layers" label="渠道新鲜度与保留期预览" />
          <p className="px-4 py-3 text-sm text-muted-foreground">
            仅统计到期资源及相关详情和文章，所有数据继续保留。
          </p>
          <DataTable
            ariaLabel="保留期预览"
            rows={data.channels}
            rowKey={(c) => c.channelId}
            emptyTitle="暂无渠道"
            columns={[
              {
                key: 'name',
                header: '渠道',
                slot: 'title',
                render: (c) => (
                  <Link to={'/channels/' + c.channelId} className="panel-link">
                    {c.name} #{c.channelId}
                  </Link>
                ),
              },
              {
                key: 'time',
                header: '最近资源更新',
                slot: 'time',
                render: (c) => (c.lastSourceAt ? <TableTime value={c.lastSourceAt} /> : '暂无资源'),
              },
              {
                key: 'days',
                header: '保留期',
                render: (c) => (c.retentionDays ? c.retentionDays + ' 天' : '永久'),
              },
              { key: 'expired', header: '到期资源', render: (c) => c.expiredSources },
              { key: 'details', header: '相关详情', render: (c) => c.affectedDetails },
              { key: 'articles', header: '相关文章', render: (c) => c.affectedArticles },
            ]}
          />
        </Card>
      )}
    </div>
  )
}
