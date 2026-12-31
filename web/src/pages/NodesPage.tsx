import { useAdapterCatalog } from '../features/channels/queries'
import { PageHeader } from '../components/layout/PageHeader'
import { Card } from '../components/ui/Card'
import { RefreshButton } from '../components/ui/Button'
import { DataTable, TableToolbar } from '../components/data/DataTable'
import { ErrorState } from '../components/feedback/ErrorState'
import { LoadingState } from '../components/feedback/LoadingState'
import { useNodes } from '../features/nodes/queries'
import { connectionRows } from '../features/nodes/connections'
import { connectionColumns, mirrorColumns } from '../features/nodes/nodeColumns'
import { formatNumber } from '../lib/format'

/**
 * 节点状态页。
 *
 * 展示 sys_node 镜像；实时在线判定由 admin 内存心跳负责，页面不推断。
 */
export function NodesPage() {
  const nodes = useNodes()
  // 能力目录来自当前连接。它和持久镜像可能在不同时间更新，保留两边独有的节点。
  const catalog = useAdapterCatalog()
  const live = catalog.isError ? undefined : catalog.data
  // 只汇总接口明确返回的镜像状态，不能把未来新增状态推断为离线。
  const mirror = nodes.isError ? undefined : nodes.data
  const online = mirror?.filter((node) => node.status === 'online').length
  const offline = mirror?.filter((node) => node.status === 'offline').length

  return (
    <div className="space-y-4 xl:space-y-5">
      <PageHeader
        title="节点监控"
        description="分别核对持久镜像和当前采集连接，派发能力以连接上报为准"
        actions={
          <RefreshButton
            busy={nodes.isFetching || catalog.isFetching}
            onClick={() => {
              void nodes.refetch()
              void catalog.refetch()
            }}
          />
        }
      />
      <Card className="cluster overflow-hidden before:hidden sm:before:block sm:before:inset-y-0 sm:before:bg-[length:auto_100%]">
        <dl className="grid max-w-[480px] grid-cols-3 divide-x py-6 text-center sm:w-3/5">
          {[
            { label: '镜像总数', value: mirror?.length },
            { label: '镜像在线', value: online },
            { label: '镜像离线', value: offline },
          ].map(({ label, value }) => (
            <div key={label}>
              <dt className="text-[13px] text-muted-foreground">{label}</dt>
              <dd className="mt-1 text-[26px] font-semibold">
                {value === undefined ? '—' : formatNumber(value)}
              </dd>
            </div>
          ))}
        </dl>
      </Card>
      <Card className="overflow-hidden">
        <TableToolbar label="采集连接能力" icon="server" total={live?.onlineCount} />
        {catalog.isError ? (
          <ErrorState message={catalog.error.message} onRetry={() => void catalog.refetch()} />
        ) : !live ? (
          <LoadingState />
        ) : (
          <>
            <p className="px-4 py-3 text-sm text-muted-foreground">
              在线 {live.onlineCount} · 已上报 {live.reportedCount} · 未上报{' '}
              {live.onlineCount - live.reportedCount}
            </p>
            {live.nodeLoads && (
              <p className="px-4 pb-3 text-xs text-muted-foreground">
                在跑合计 {live.nodeLoads.reduce((sum, n) => sum + n.runningTasks, 0)} · 心跳在跑数 /
                调度上限，注册初值为零，实际派发还需核对在途任务
              </p>
            )}
            {!live.executionNodes && !live.nodeLoads && live.onlineCount !== 0 ? (
              <p className="p-4">当前目录缺少执行能力明细</p>
            ) : (
              <DataTable
                rows={connectionRows(live)}
                rowKey={(n) => n.nodeId}
                ariaLabel="采集连接能力"
                emptyTitle={live.onlineCount ? '暂无能力上报' : '暂无在线采集节点'}
                columns={connectionColumns}
              />
            )}
          </>
        )}
      </Card>
      <Card className="overflow-hidden">
        <TableToolbar label="节点列表" icon="network" total={mirror?.length} />
        {nodes.isLoading ? (
          <LoadingState />
        ) : nodes.isError ? (
          <ErrorState message={nodes.error.message} onRetry={() => void nodes.refetch()} />
        ) : (
          <DataTable
            columns={mirrorColumns}
            rows={nodes.data ?? []}
            rowKey={(node) => node.nodeId}
            emptyTitle="暂无节点"
            emptyDescription="采集或处理节点连接到控制台后，将显示在这里"
            ariaLabel="节点列表"
          />
        )}
      </Card>
    </div>
  )
}
