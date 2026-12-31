import { useIsFetching, useQueryClient } from '@tanstack/react-query'
import { Link } from 'react-router-dom'
import { useListNavigation } from '../lib/useListParams'
import { PageHeader } from '../components/layout/PageHeader'
import { RefreshButton } from '../components/ui/Button'
import { ArticleQualityPanel } from '../features/operations/ArticleQualityPanel'
import { ChannelDiagnostics } from '../features/operations/ChannelDiagnostics'
import { FaultPanel } from '../features/operations/FaultPanel'
import { HostWaitPanel } from '../features/operations/HostWaitPanel'
import { JobPanel } from '../features/operations/JobPanel'
import { OperationsSummary } from '../features/operations/OperationsSummary'
import { ReplayPanel } from '../features/operations/ReplayPanel'
import { ResumeDialog } from '../features/operations/ResumeDialog'
import { TrendPanel } from '../features/operations/TrendPanel'
import { jobParams, operationAlerts } from '../features/operations/diagnostics'
import { useOperations, type ResumeTarget } from '../features/operations/queries'
import { useRecoveryTarget } from '../features/operations/useDiagnosticNavigation'
import { queryKeys } from '../lib/query-keys'

/** 监控与作业独立刷新，单侧异常仍可使用另一侧排查。 */
export default function OperationsPage() {
  const query = useOperations()
  const [params, setParams] = useListNavigation()
  const initial = params.get('detail') ?? ''
  const showJob = (id: number) => setParams(jobParams(params, { id: String(id) }))
  // 选中时冻结恢复编号，自动刷新不得把确认操作转移到新许可。
  const [selected, setSelected] = useRecoveryTarget<ResumeTarget>()
  const data = query.data
  const alerts = operationAlerts(data)
  const alerted = new Set(alerts.flatMap(({ id }) => (id ? [id] : [])))
  // 手动刷新还要复核当前游标的两类隔离记录，不请求已翻过的历史页。
  const client = useQueryClient()
  const monitoring = useIsFetching({ queryKey: queryKeys.operations })
  const jobs = useIsFetching({ queryKey: queryKeys.articles.jobs })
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
              busy={monitoring + jobs > 0}
              onClick={() => {
                void client.refetchQueries({ queryKey: queryKeys.operations, type: 'active' })
                void client.refetchQueries({ queryKey: queryKeys.articles.jobs, type: 'active' })
              }}
            />
          </>
        }
      />
      <OperationsSummary query={query} alerts={alerts} onJob={showJob} />
      {!query.isError && !!data?.hostWaits?.length && (
        <HostWaitPanel waits={data.hostWaits} onReview={setSelected} />
      )}
      <ArticleQualityPanel />
      <TrendPanel />
      <ReplayPanel key={initial} initial={initial} onQueued={showJob} />
      <JobPanel onResume={setSelected} />
      {!!data?.detailFaults && <FaultPanel kind="detail" />}
      {!!data?.incrementalFaults && <FaultPanel kind="article" />}
      {selected && <ResumeDialog target={selected} onClose={() => setSelected()} />}
      {data && !query.isError && <ChannelDiagnostics channels={data.channels} alerted={alerted} />}
    </div>
  )
}
