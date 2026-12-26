import { useEffect, useState } from 'react'
import { Input } from '../components/ui/Input'
import { Select } from '../components/ui/Select'
import { Dialog } from '../components/ui/Dialog'
import { ChannelDiagnostics } from '../features/operations/ChannelDiagnostics'
import { ArticleQualityPanel } from '../features/operations/ArticleQualityPanel'
import { TrendPanel } from '../features/operations/TrendPanel'
import { alertTarget, structuredTarget } from '../features/operations/diagnostics'
import { diagnosisPath } from '../lib/diagnostics'
import { useIsFetching, useQueryClient } from '@tanstack/react-query'
import { queryKeys } from '../lib/query-keys'
import type { ArticleJob } from '../api/endpoints/operations'
import { Pagination } from '../components/data/Pagination'
import { Link, useLocation, useSearchParams } from 'react-router-dom'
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

/** 多个诊断字段共用绝对时间，便于核对数据库记录。
 * @param value 服务端记录的时刻。
 * @returns 以控制台时区显示的绝对时间。
 */
function absoluteTime(value: string) {
  return <TableTime value={value} absolute />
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
  const location = useLocation()
  // 页内过滤通过路由完成，需要主动把键盘焦点移到对应作业列表。
  useEffect(() => {
    if (location.hash === '#jobs') document.getElementById('jobs')?.focus()
  }, [location])
  const resume = useResumeOperation()
  // 选中时冻结恢复编号，自动刷新不得把确认操作转移到新许可。
  const [selected, setSelected] = useState<ArticleJob | { host: string; id: string }>()
  const review = selected && 'host' in selected
  // 保留原文预填编号，筛选不清空提交结果。切换条件时从第一页开始。
  const jobParams = (values: Record<string, string>) => {
    const next = new URLSearchParams(params)
    for (const key of ['id', 'kind', 'status', 'page']) next.delete(key)
    for (const [key, value] of Object.entries(values)) next.set(key, value)
    return next
  }
  const filter = (values: Record<string, string>) => setParams(jobParams(values))
  const data = query.data
  const known = new Set(data?.channels.map((c) => c.channelId))
  // 仅旧服务退回文案匹配。告警级别筛选只约束展示，不改变待核对渠道的全集。
  const [level, setLevel] = useState('')
  const alerts =
    data?.alertItems?.map((item) => ({ ...item, ...structuredTarget(item, known) })) ??
    data?.alerts.map((message) => ({
      key: message,
      message,
      severity: '',
      source: undefined,
      job: undefined,
      ...alertTarget(message, known),
    })) ??
    []
  const visible = data?.alertItems && level ? alerts.filter((a) => a.severity === level) : alerts
  const alerted = new Set(alerts.flatMap(({ id }) => (id ? [id] : [])))
  // 手动刷新还要复核当前游标的两类隔离记录，不请求已翻过的历史页。
  const client = useQueryClient()
  const monitoring = useIsFetching({ queryKey: queryKeys.operations })
  // 从服务端取可执行队列的最早等待项，避免分页或用户筛选隐藏停滞的重放。
  const ready = data?.oldestReadyReplay
  // 心跳只证明进程在工作，成功产出和换版等待使用各自的数据库时间。
  const cycle = data?.incremental
  return (
    <div className="space-y-4 xl:space-y-5">
      <PageHeader
        title="运行保障"
        description="监测采集与加工进度，查看保留期影响"
        actions={
          <>
            {data && !query.isError && (
              <Link className="panel-link" to={'?' + params + '#diagnostics'}>
                渠道诊断
              </Link>
            )}
            <Link className="panel-link" to="/nodes">
              节点能力
            </Link>
            <Link className="panel-link" to="/articles">
              浏览文章
            </Link>
            <RefreshButton
              busy={monitoring > 0 || jobs.isFetching}
              onClick={() => {
                void client.refetchQueries({ queryKey: queryKeys.operations, type: 'active' })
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
              ['增量拒写', data.incrementalFaults ?? '—'],
              ['新稿或变更', cycle?.freshPending ?? '—'],
              ['换版待办', cycle?.upgradePending ?? '—'],
              ['到期重试', cycle?.retryPending ?? '—'],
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
              {data.alertItems && data.alerts.length > 0 && (
                <select
                  aria-label="告警级别"
                  className="appearance-auto pr-3"
                  value={level}
                  onChange={(e) => setLevel(e.target.value)}
                >
                  <option value="">全部级别</option>
                  <option value="critical">紧急</option>
                  <option value="warning">提醒</option>
                </select>
              )}
              <span className="text-sm text-muted-foreground">
                最近周期加工 {data.lastCycleAt ? absoluteTime(data.lastCycleAt) : '尚无记录'}
              </span>
            </div>
            <div className="flex flex-wrap gap-3 p-4 text-sm">
              {[
                ['最早可执行文章', cycle?.oldestReadyAt],
                ['换版积压起点', cycle?.upgradeSince],
                ['最近增量成功', cycle?.lastSuccessAt],
              ].map(([label, value]) => (
                <span key={label}>
                  {label} {value ? absoluteTime(value) : '—'}
                </span>
              ))}
            </div>
            {data.oldestQueuedAt && (
              <p className="p-4 text-sm">最早排队 {absoluteTime(data.oldestQueuedAt)}</p>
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
                <span>可执行等待起点 {absoluteTime(ready.readySince)}</span>
                <span>{ready.lastId ? '游标 #' + ready.lastId : '尚未推进'}</span>
                <span>
                  最近推进 {ready.lastProgressAt ? absoluteTime(ready.lastProgressAt) : '暂无记录'}
                </span>
              </div>
            )}
            {data.alerts.length > 0 && (
              <ul className="space-y-2 p-4 text-sm">
                {!visible.length && <li>当前级别无告警</li>}
                {visible.map(({ key, severity, message, task, id, conflicts, source, job }) => (
                  <li key={key} className="flex flex-wrap items-center gap-2 break-all">
                    {severity &&
                      (severity === 'critical' ? (
                        <Badge tone="danger">紧急</Badge>
                      ) : (
                        <Badge tone="warning">提醒</Badge>
                      ))}
                    {job ? (
                      <Link
                        className="panel-link"
                        to={'?' + jobParams({ id: String(job) }) + '#jobs'}
                      >
                        {message}
                      </Link>
                    ) : task ? (
                      <Link className="panel-link" to={'/tasks?task=' + task}>
                        {message}
                      </Link>
                    ) : id ? (
                      <Link className="panel-link" to={diagnosisPath(id, params)}>
                        {message}
                      </Link>
                    ) : (
                      message
                    )}
                    {source && (
                      <Link
                        className="panel-link"
                        to={'/raw-data/sources/' + source + '?channelId=' + id}
                      >
                        资源 #{source}
                      </Link>
                    )}
                    {conflicts.map((value) => (
                      <Link key={value} className="panel-link" to={'/tasks?task=' + value}>
                        核对任务 #{value}
                      </Link>
                    ))}
                  </li>
                ))}
              </ul>
            )}
            {data.pausedJobs > 0 && (
              <div className="p-4">
                <Link
                  className="panel-link"
                  to={'?' + jobParams({ kind: 'replay', status: 'paused' })}
                >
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
                      {leaseUntil && absoluteTime(leaseUntil)}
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
                      {reason} · 冷却至 {cooldownUntil && absoluteTime(cooldownUntil)}
                    </>
                  )}
                </div>
              ))}
            </Card>
          )}
        </>
      )}
      <ArticleQualityPanel />
      <TrendPanel />
      <ReplayPanel key={initial} initial={initial} onQueued={(id) => filter({ id: String(id) })} />
      <Card id="jobs" tabIndex={-1}>
        <TableToolbar icon="clock" label="加工作业" total={jobs.data?.total} />
        <form
          key={JSON.stringify(filters)}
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
                    {job.lastProgressAt && <p>推进于 {absoluteTime(job.lastProgressAt)}</p>}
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
                      {job.nextAttemptAt && <p>下次重试 {absoluteTime(job.nextAttemptAt)}</p>}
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
      {data && !query.isError && <ChannelDiagnostics channels={data.channels} alerted={alerted} />}
    </div>
  )
}
