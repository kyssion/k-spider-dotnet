import { Link } from 'react-router-dom'
import type { RecentFailureView } from '../api/types'
import { DataTable, TableTime, type DataTableColumn } from '../components/data/DataTable'
import { StatusBadge } from '../components/data/StatusBadge'
import { ErrorState } from '../components/feedback/ErrorState'
import { LoadingState } from '../components/feedback/LoadingState'
import { PageHeader } from '../components/layout/PageHeader'
import { Button, RefreshButton } from '../components/ui/Button'
import { Card } from '../components/ui/Card'
import { Icon, type IconName } from '../components/ui/Icon'
import { TaskDistribution } from '../features/overview/TaskDistribution'
import { useOverview } from '../features/overview/queries'
import { formatDateTime } from '../lib/dates'
import { formatNumber } from '../lib/format'
import { usePreferences } from '../stores/preferences'

/** 最近失败按接口顺序展示；ID 用于定位详情，状态用于保留同类任务列表。 */
const FAILURE_COLUMNS: Array<DataTableColumn<RecentFailureView>> = [
  {
    key: 'task',
    header: '任务 ID',
    slot: 'title',
    render: (row) => (
      <Link
        className="font-mono text-primary hover:underline"
        to={`/tasks?status=${row.status}&task=${row.taskId}`}
      >
        #{row.taskId}
      </Link>
    ),
  },
  {
    key: 'channel',
    header: '渠道 ID',
    render: (row) => (
      <Link className="font-mono hover:text-primary" to={`/channels/${row.channelId}`}>
        #{row.channelId}
      </Link>
    ),
  },
  {
    key: 'status',
    header: '状态',
    slot: 'status',
    render: (row) => <StatusBadge kind="task" status={row.status} />,
  },
  { key: 'fail', header: '失败次数', render: (row) => row.failCount },
  {
    key: 'error',
    header: '最近错误',
    render: (row) => (
      <span
        className="block text-muted-foreground sm:max-w-[30vw] sm:truncate"
        title={row.lastError ?? ''}
      >
        {row.lastError ?? '—'}
      </span>
    ),
  },
  {
    key: 'updated',
    header: '更新时间',
    slot: 'time',
    render: (row) => <TableTime value={row.updatedAt} />,
  },
]

/** 缺少快照与业务计数为零含义不同，所有指标共用同一占位规则。 */
function count(value?: number) {
  return value === undefined ? '—' : formatNumber(value)
}

/** 总览仅展示 /api/overview 的当前快照，不以默认计数或历史推算代替请求结果。 */
export function OverviewPage() {
  const overview = useOverview()
  const timeZone = usePreferences((state) => state.timeZone)
  const { channels, tasks, nodes, recentFailures, generatedAt } = overview.data ?? {}
  // 包含等待重试的两类失败任务，不计入成功、取消与放弃三种终态。
  const nonTerminal =
    tasks &&
    ['pushing', 'push_failed', 'pushed', 'running', 'run_failed'].reduce(
      (sum, key) => sum + (tasks.byStatus[key] ?? 0),
      0,
    )
  const failed = overview.isError || (!overview.isPending && !overview.data)

  return (
    <div className="flex flex-col gap-4 compact:gap-3 roomy:gap-5">
      <PageHeader
        title="系统总览"
        actions={
          <>
            {generatedAt && (
              <time
                dateTime={generatedAt}
                title={generatedAt}
                className="mr-2 flex items-center gap-1.5 text-[13px] text-muted-foreground"
              >
                <Icon name="clock" className="hidden sm:block" />
                <span className="hidden sm:inline">
                  更新于 {formatDateTime(generatedAt, timeZone)}
                </span>
                <span className="sm:hidden">{formatDateTime(generatedAt, timeZone).slice(-8)}</span>
              </time>
            )}
            <RefreshButton busy={overview.isFetching} onClick={() => void overview.refetch()} />
          </>
        }
      />
      {failed && (
        <div
          role="alert"
          className="flex flex-wrap items-center gap-2 rounded-lg border border-destructive/20 bg-destructive/5 px-4 py-3 text-sm text-destructive"
        >
          <Icon name="alert" />
          {overview.data ? '更新失败，当前显示上次快照' : '总览数据加载失败'}
          <span className="text-xs wrap-anywhere">{overview.error?.message}</span>
          <Button
            className="ml-auto"
            variant="outline"
            size="sm"
            disabled={overview.isFetching}
            onClick={() => void overview.refetch()}
          >
            重试
          </Button>
        </div>
      )}

      <section aria-label="关键指标" className="grid grid-cols-2 gap-3 md:grid-cols-4 xl:gap-5">
        <MetricCard
          icon="layers"
          tone="bg-chart-1/10 text-chart-1"
          label="渠道总数"
          value={channels?.total}
          to="/channels"
        >
          <span>启用 {count(channels?.active)}</span>
          <span>暂停 {count(channels?.paused)}</span>
        </MetricCard>
        <MetricCard
          icon="list"
          tone="bg-violet/10 text-violet"
          label="任务总数"
          value={tasks?.total}
          to="/tasks"
        >
          <span>成功 {count(tasks && (tasks.byStatus.success ?? 0))}</span>
          <span>已取消 {count(tasks && (tasks.byStatus.cancelled ?? 0))}</span>
        </MetricCard>
        <MetricCard
          icon="activity"
          tone="bg-chart-2/10 text-chart-2"
          label="非终态任务"
          value={nonTerminal}
          to="/tasks"
        >
          <span>运行中 {count(tasks && (tasks.byStatus.running ?? 0))}</span>
          <span>已推送 {count(tasks && (tasks.byStatus.pushed ?? 0))}</span>
        </MetricCard>
        <MetricCard
          icon="alert"
          tone="bg-chart-5/10 text-chart-5"
          label="最近失败"
          value={recentFailures?.length}
          to="#failures"
        >
          最多展示 10 条
        </MetricCard>
      </section>

      <section className="grid gap-4 md:grid-cols-[minmax(0,1.55fr)_minmax(0,1fr)] xl:gap-5">
        <TaskDistribution tasks={tasks} />
        <Card
          role="region"
          aria-label="节点概况"
          className="cluster flex min-h-56 flex-col compact:min-h-0"
        >
          <div className="panel-head">
            <h2 className="panel-title">
              <Icon name="network" />
              节点概况
            </h2>
            <Link to="/nodes" className="panel-link">
              查看节点
              <Icon name="arrow-right" />
            </Link>
          </div>
          <div className="flex flex-1 flex-col justify-center px-5 pb-5 xl:px-7">
            <p className="text-sm text-muted-foreground">在线节点</p>
            <p className="mt-1 flex items-baseline gap-2">
              <strong className="text-[32px] font-semibold">{count(nodes?.online)}</strong>
              <span className="text-base text-muted-foreground">/ {count(nodes?.total)}</span>
            </p>
            <p className="mt-4 flex items-center gap-2 text-[13px] text-muted-foreground">
              <span className="size-2 rounded-full bg-muted-foreground/60" />
              离线节点
              <strong className="font-semibold text-foreground">{count(nodes?.offline)}</strong>
            </p>
          </div>
        </Card>
      </section>

      <Card id="failures" className="overflow-hidden">
        <div className="panel-head">
          <h2 className="panel-title">
            <Icon name="alert" />
            最近失败任务
          </h2>
          <Link className="panel-link" to="/tasks">
            查看任务
            <Icon name="arrow-right" />
          </Link>
        </div>
        {recentFailures ? (
          <DataTable
            columns={FAILURE_COLUMNS}
            rows={recentFailures}
            rowKey={(row) => row.taskId}
            emptyTitle="暂无失败任务"
            ariaLabel="最近失败任务"
          />
        ) : failed ? (
          <ErrorState title="无法读取失败记录" message="请检查服务连接后重试" />
        ) : (
          <LoadingState label="正在加载总览…" />
        )}
      </Card>
    </div>
  )
}

/** 指标卡以文字描述计数口径；点击可进入对应列表或失败明细。 */
function MetricCard({
  icon,
  label,
  value,
  children,
  tone,
  to,
}: {
  icon: IconName
  label: string
  value?: number
  children: React.ReactNode
  tone: string
  to: string
}) {
  return (
    <Link
      className="panel flex flex-col gap-1 p-3 transition hover:border-primary/50 min-[850px]:px-4 xl:px-5 roomy:py-5"
      to={to}
      reloadDocument={to.startsWith('#')}
    >
      <div className="flex items-center justify-between gap-1">
        <span className="text-sm font-medium text-muted-foreground">{label}</span>
        <span
          className={`grid size-8 shrink-0 place-items-center rounded-[10px] roomy:size-9 ${tone}`}
        >
          <Icon name={icon} className="size-[19px]" />
        </span>
      </div>
      <span className="w-full text-[30px] leading-9 font-semibold tracking-tight break-all">
        {count(value)}
      </span>
      <div className="metric-detail">{children}</div>
    </Link>
  )
}
