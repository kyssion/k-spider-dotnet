import { useListNavigation } from '../../lib/useListParams'
import { ResumeDialog } from './ResumeDialog'
import { useRecoveryTarget, useSectionFocus } from './useDiagnosticNavigation'
import { filterFields, patchParams, positiveInt } from '../../lib/listParams'
import type { ArticleJob } from '../../api/endpoints/operations'
import { DataTable, TableTime, TableToolbar } from '../../components/data/DataTable'
import { Pagination } from '../../components/data/Pagination'
import { ErrorState } from '../../components/feedback/ErrorState'
import { Badge } from '../../components/ui/Badge'
import { Button } from '../../components/ui/Button'
import { Card } from '../../components/ui/Card'
import { Input } from '../../components/ui/Input'
import { Select } from '../../components/ui/Select'
import { jobParams } from './diagnostics'
import { useArticleJobs } from './queries'

/** 失败优先于跳过。旧作业缺少跳过计数时，不能据此认定区间为空。 */
function completedLabel(job: ArticleJob) {
  if (job.failed) return '完成含失败'
  if (job.kind === 'replay' && !job.succeeded && job.skipped === 0) return '区间无记录'
  return job.skipped ? '完成含跳过' : '已完成'
}

/** 作业按地址栏独立轮询，监控失败时仍可查询。 */
export function JobPanel() {
  const [params, setParams] = useListNavigation()
  const filters = {
    id: params.get('id') ?? '',
    kind: params.get('kind') ?? '',
    status: params.get('status') ?? '',
    page: positiveInt(params.get('page')) ?? 1,
  }
  const jobs = useArticleJobs(filters)
  useSectionFocus('jobs')
  // undefined 表示关闭，null 表示原确认已失效。后续读回相同数据也不能恢复原授权。
  const [selected, select] = useRecoveryTarget<ArticleJob['resume']>()
  // 自动重试期间缓存仍有上次的作业，第一次读失败就撤销原确认。
  if (
    selected &&
    (jobs.failureCount > 0 ||
      !jobs.data?.items.some((job) => job.resume?.version === selected.version))
  ) {
    select(null)
  }
  const filter = (values: Record<string, string>) => setParams(jobParams(params, values))
  return (
    <Card id="jobs" tabIndex={-1}>
      <TableToolbar icon="clock" label="加工作业" total={jobs.data?.total} />
      <form
        key={JSON.stringify(filters)}
        className="flex flex-wrap items-end gap-3 border-b p-4"
        onSubmit={(e) => {
          e.preventDefault()
          filter(filterFields(e.currentTarget, ['id', 'kind', 'status']))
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
                  ? '重放 #' +
                    job.id +
                    ' · ' +
                    (job.fromId ? job.fromId + ' – ' + job.toId : '编号无法核对')
                  : '增量 #' + job.id,
            },
            {
              key: 'state',
              header: '状态',
              slot: 'status',
              render: (job) =>
                job.resume ? (
                  <Button variant="outline" size="sm" onClick={() => select(job.resume)}>
                    恢复暂停作业
                  </Button>
                ) : job.status === 'paused' ? (
                  '已暂停'
                ) : job.status === 'queued' ? (
                  <Badge tone="running">{job.nextAttemptAt ? '等待重试' : '等待处理'}</Badge>
                ) : (
                  <Badge tone={job.failed || job.skipped ? 'warning' : 'success'}>
                    {completedLabel(job)}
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
      {!jobs.isError && jobs.data && (jobs.data.total > jobs.data.pageSize || filters.page > 1) && (
        <Pagination
          {...jobs.data}
          onPageChange={(page) => setParams(patchParams(params, { page }))}
        />
      )}
      {selected !== undefined && <ResumeDialog target={selected} onClose={() => select()} />}
    </Card>
  )
}
