import { useState } from 'react'
import { Input } from '../components/ui/Input'
import { Select } from '../components/ui/Select'
import { Dialog } from '../components/ui/Dialog'
import { StatusBadge } from '../components/data/StatusBadge'
import type { ArticleJob } from '../api/endpoints/operations'
import { Pagination } from '../components/data/Pagination'
import { Link, useSearchParams } from 'react-router-dom'
import { useOperations, useArticleJobs, useResumeOperation } from '../features/operations/queries'
import { FaultPanel } from '../features/operations/FaultPanel'
import { ReplayPanel } from '../features/operations/ReplayPanel'
import { PageHeader } from '../components/layout/PageHeader'
import { DataTable, TableTime, TableToolbar } from '../components/data/DataTable'
import { Button, RefreshButton } from '../components/ui/Button'
import { Card } from '../components/ui/Card'
import { Badge } from '../components/ui/Badge'
import { LoadingState } from '../components/feedback/LoadingState'
import { ErrorState } from '../components/feedback/ErrorState'

// 旧报告按原有页码和完成标记展示，未知提交需要先核对入库结果。
const listStopLabels = {
  completed: '列表完成',
  scan_limit: '扫描触顶',
  read_error: '读取失败',
  parse_error: '解析失败',
  write_error: '写入已回滚',
  unknown: '写入结果待核对',
}

/** 监控与作业独立刷新，单侧异常仍可使用另一侧排查。 */
export default function OperationsPage() {
  const query = useOperations()
  const [params, setParams] = useSearchParams()
  const initial = params.get('detail') ?? ''
  const filters = {
    id: params.get('id') ?? '',
    kind: params.get('kind') ?? '',
    status: params.get('status') ?? '',
    page: Number(params.get('page') || 1),
  }
  const jobs = useArticleJobs(filters)
  const resume = useResumeOperation()
  // 选中时冻结恢复编号，自动刷新不得把确认操作转移到新许可。
  const [selected, setSelected] = useState<ArticleJob | { host: string; id: string }>()
  const review = selected && 'host' in selected
  // 保留原文预填编号，筛选不清空提交结果。切换条件时从第一页开始。
  const filter = (values: Record<string, string>) =>
    setParams(initial ? { ...values, detail: initial } : values)
  const data = query.data
  // 从服务端取可执行队列的最早等待项，避免分页或用户筛选隐藏停滞的重放。
  const ready = data?.oldestReadyReplay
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
              ['上轮可执行待办', data.pending ?? '—'],
              ['失败文章', data.failedArticles],
              ['待处理重放', data.queuedJobs],
              ['重放等待重试', data.retryingJobs],
              ['暂停重放', data.pausedJobs],
              ['当前待加工原文', data.waitingArticles],
              ['不支持的原文', data.unsupportedDetails],
              ['增量拒写', data.incrementalFaults ?? 0],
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
            {data.oldestQueuedAt && (
              <p className="p-4 text-sm">
                最早排队 <TableTime value={data.oldestQueuedAt} absolute />
              </p>
            )}
            {ready && (
              <div className="flex flex-wrap items-center gap-3 p-4 text-sm">
                <Button
                  variant="outline"
                  size="sm"
                  onClick={() => filter({ id: String(ready.id) })}
                >
                  查看重放 #{ready.id}
                </Button>
                <span>
                  可执行等待起点 <TableTime value={ready.readySince} absolute />
                </span>
                <span>{ready.lastId ? '游标 #' + ready.lastId : '尚未推进'}</span>
                <span>
                  最近推进{' '}
                  {ready.lastProgressAt ? (
                    <TableTime value={ready.lastProgressAt} absolute />
                  ) : (
                    '暂无记录'
                  )}
                </span>
              </div>
            )}
            {data.alerts.length > 0 && (
              <ul className="space-y-2 p-4 text-sm">
                {data.alerts.map((alert) => {
                  // 只对包含明确任务号的异常生成入口，不从任意日志中提取链接。
                  const task = /^任务 #(\d+) /.exec(alert)?.[1]
                  return (
                    <li key={alert}>
                      {task ? (
                        <Link className="panel-link" to={'/tasks?task=' + task}>
                          {alert}
                        </Link>
                      ) : (
                        alert
                      )}
                    </li>
                  )
                })}
              </ul>
            )}
            {data.pausedJobs > 0 && (
              <div className="p-4">
                <Link className="panel-link" to="/operations?kind=replay&status=paused">
                  查看暂停作业
                </Link>
              </div>
            )}
            {data.failedArticles > 0 && (
              <div className="p-4">
                <Link className="panel-link" to="/articles?status=failed">
                  排查失败文章
                </Link>
              </div>
            )}
          </Card>
          {!!data.hostWaits?.length && (
            <Card>
              <TableToolbar icon="clock" label="主机等待" />
              {data.hostWaits.map(({ host, reviewId, cooldownUntil, leaseUntil, reason }) => (
                <div key={host} className="flex flex-wrap items-center gap-3 p-4 text-sm">
                  <strong className="break-all">{host}</strong>
                  {reviewId ? (
                    <>
                      <Badge tone="warning">释放待核对</Badge>
                      {leaseUntil && <TableTime value={leaseUntil} absolute />}
                      <Button
                        onClick={() => {
                          resume.reset()
                          setSelected({ host, id: reviewId })
                        }}
                      >
                        核对主机
                      </Button>
                    </>
                  ) : (
                    <>
                      {reason} · 冷却至{' '}
                      {cooldownUntil && <TableTime value={cooldownUntil} absolute />}
                    </>
                  )}
                </div>
              ))}
            </Card>
          )}
        </>
      )}
      <ReplayPanel key={initial} initial={initial} onQueued={(id) => filter({ id: String(id) })} />
      <Card>
        <TableToolbar icon="clock" label="加工作业" total={jobs.data?.total} />
        <form
          key={params.toString()}
          className="flex flex-wrap items-end gap-3 border-b p-4"
          onSubmit={(e) => {
            e.preventDefault()
            const fields = new FormData(e.currentTarget)
            filter(
              Object.fromEntries(
                ['id', 'kind', 'status']
                  .map((k) => [k, String(fields.get(k))])
                  .filter(([, v]) => v),
              ),
            )
          }}
        >
          <Input name="id" label="作业编号" type="number" min={1} defaultValue={filters.id} />
          <Select name="kind" label="作业类型" defaultValue={filters.kind}>
            <option value="">全部类型</option>
            <option value="replay">重放</option>
            <option value="incremental">增量</option>
          </Select>
          <Select name="status" label="作业状态" defaultValue={filters.status}>
            <option value="">全部状态</option>
            <option value="queued">排队</option>
            <option value="paused">暂停</option>
            <option value="completed">完成</option>
          </Select>
          <Button type="submit">筛选作业</Button>
          <Button variant="outline" type="reset" onClick={() => filter({})}>
            重置
          </Button>
        </form>
        {jobs.isError ? (
          <ErrorState message={jobs.error.message} onRetry={() => void jobs.refetch()} />
        ) : (
          <DataTable
            ariaLabel="加工作业"
            rows={jobs.data?.items ?? []}
            loading={jobs.isPending}
            rowKey={(job) => job.id}
            emptyTitle="没有匹配的作业"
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
                  job.status === 'paused' ? (
                    <Button
                      variant="outline"
                      size="sm"
                      onClick={() => {
                        resume.reset()
                        setSelected(job)
                      }}
                    >
                      恢复暂停作业
                    </Button>
                  ) : job.status === 'queued' ? (
                    <Badge tone="running">{job.nextAttemptAt ? '等待重试' : '等待处理'}</Badge>
                  ) : (
                    <Badge tone={job.failed || job.skipped ? 'warning' : 'success'}>
                      {job.failed
                        ? '完成含失败'
                        : job.kind === 'replay' && !job.succeeded && job.skipped === 0
                          ? '区间无记录'
                          : job.skipped
                            ? '完成含跳过'
                            : '已完成'}
                    </Badge>
                  ),
              },
              {
                key: 'cursor',
                header: '最后详情',
                render: (job) => (
                  <div>
                    {job.lastId || '—'}
                    {job.lastProgressAt && (
                      <p>
                        推进于 <TableTime value={job.lastProgressAt} absolute />
                      </p>
                    )}
                  </div>
                ),
              },
              {
                key: 'counts',
                header: '成功 / 失败 / 跳过',
                render: (job) => job.succeeded + ' / ' + job.failed + ' / ' + (job.skipped ?? '—'),
              },
              {
                key: 'error',
                header: '存储故障',
                render: (job) =>
                  job.lastError ? (
                    <div>
                      {job.lastError} × {job.storageFailures}
                      {job.storageDetailId && <p>详情 #{job.storageDetailId}</p>}
                      {job.nextAttemptAt && (
                        <p>
                          下次重试 <TableTime value={job.nextAttemptAt} absolute />
                        </p>
                      )}
                    </div>
                  ) : (
                    '—'
                  ),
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
        {!jobs.isError &&
          jobs.data &&
          (jobs.data.total > jobs.data.pageSize || filters.page > 1) && (
            <Pagination
              {...jobs.data}
              onPageChange={(page) => {
                params.set('page', String(page))
                setParams(params)
              }}
            />
          )}
      </Card>
      {!!data?.detailFaults && <FaultPanel kind="detail" />}
      {!!data?.incrementalFaults && <FaultPanel kind="article" />}
      {selected && (
        <Dialog
          open
          title={review ? '解除主机等待' : '恢复重放'}
          busy={resume.isPending}
          onClose={() => setSelected(undefined)}
          footer={
            <Button
              disabled={review && resume.isError}
              loading={resume.isPending}
              onClick={() =>
                resume.mutate(selected.id, { onSuccess: () => setSelected(undefined) })
              }
            >
              {review ? '已核对，确认解除' : '确认恢复'}
            </Button>
          }
        >
          {review ? (
            <p className="break-all">
              确认 {selected.host} 的原请求已结束，且来源要求的等待时间已过。无法确认时请关闭。
            </p>
          ) : (
            <p>
              请先排除存储故障。作业 #{selected.id} 将从详情 #
              {Math.max(selected.fromId ?? 1, selected.lastId + 1)} 继续。
            </p>
          )}
          {resume.error && <p role="alert">{resume.error.message}</p>}
        </Dialog>
      )}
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
                  <div>
                    <Link to={'/channels/' + c.channelId} className="panel-link">
                      {c.name} #{c.channelId}
                    </Link>
                    {c.stale && <Badge tone="warning">已过期</Badge>}
                    {c.noNewData && !c.stale && <Badge tone="warning">长期无新增</Badge>}
                  </div>
                ),
              },
              {
                key: 'latest',
                header: '最近任务',
                render: (c) =>
                  c.latestTaskId ? (
                    <div className="space-y-1">
                      <Link className="panel-link" to={'/tasks?task=' + c.latestTaskId}>
                        任务 #{c.latestTaskId}
                      </Link>{' '}
                      {c.latestTaskStatus && (
                        <StatusBadge kind="task" status={c.latestTaskStatus} />
                      )}
                      {c.latestTaskAt && (
                        <p>
                          <TableTime value={c.latestTaskAt} absolute />
                        </p>
                      )}
                      {c.latestTaskError && <p className="break-all">{c.latestTaskError}</p>}
                    </div>
                  ) : (
                    '—'
                  ),
              },
              {
                key: 'production',
                header: '最近采集产出',
                render: (c) =>
                  c.reportTaskId ? (
                    <div className="space-y-1">
                      <Link className="panel-link" to={'/tasks?task=' + c.reportTaskId}>
                        任务 #{c.reportTaskId}
                      </Link>
                      {typeof c.completedPages === 'number' && (
                        <p>
                          本次已完成 {c.completedPages} 页 ·{' '}
                          {typeof c.failedPage === 'number' ? (
                            <Badge tone="warning">
                              第 {c.failedPage} 页
                              {c.listStopReason ? listStopLabels[c.listStopReason] : '失败'}
                            </Badge>
                          ) : c.listStopReason ? (
                            listStopLabels[c.listStopReason]
                          ) : c.listComplete ? (
                            '列表完成'
                          ) : (
                            '列表未完成'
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
                  ) : (
                    '—'
                  ),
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
                    {!!c.invalidRetryDetails && (
                      <p>
                        重试时间异常 {c.invalidRetryDetails} 条
                        {c.invalidRetrySourceId && ' · 资源 #' + c.invalidRetrySourceId}
                      </p>
                    )}
                    {!!c.retryingDetails && <p>内容退避 {c.retryingDetails}</p>}
                    {!!c.isolatedDetails && <p>存储隔离 {c.isolatedDetails}</p>}
                    {c.blockedDetails > 0 && (
                      <Badge tone="warning">等待兼容节点 {c.blockedDetails}</Badge>
                    )}
                  </div>
                ),
              },
              {
                key: 'review',
                header: '任务复核',
                render: (c) => {
                  const id = c.inactiveTaskId ?? c.abandonedTaskId
                  return id ? (
                    <Link className="panel-link" to={'/tasks?task=' + id}>
                      {c.inactiveTaskId ? '无进展' : '已放弃'} #{id}
                    </Link>
                  ) : (
                    '—'
                  )
                },
              },
              ...(
                ['lastAttemptAt', 'lastSuccessfulRoundAt', 'lastSuccessAt', 'lastAddedAt'] as const
              ).map((key, i) => ({
                key,
                header: ['最近尝试', '最近成功轮次', '最近成功详情', '最近新增详情'][i],
                render: (c: (typeof data.channels)[number]) =>
                  c[key] ? <TableTime value={c[key]} /> : '—',
              })),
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
