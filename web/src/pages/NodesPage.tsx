import { PageHeader } from '../components/layout/PageHeader'
import { Card } from '../components/ui/Card'
import { RefreshButton } from '../components/ui/Button'
import { Icon } from '../components/ui/Icon'
import {
  DataTable,
  TableToolbar,
  TableTime,
  type DataTableColumn,
} from '../components/data/DataTable'
import { StatusBadge } from '../components/data/StatusBadge'
import { ErrorState } from '../components/feedback/ErrorState'
import { LoadingState } from '../components/feedback/LoadingState'
import { useNodes } from '../features/nodes/queries'
import { formatNumber } from '../lib/format'
import type { NodeView } from '../api/types'

/**
 * 节点状态页。
 *
 * 展示 sys_node 镜像；实时在线判定由 admin 内存心跳负责，页面不推断。
 */
export function NodesPage() {
  const nodes = useNodes()
  // 只汇总接口明确返回的镜像状态，不能把未来新增状态推断为离线。
  const online = nodes.data?.filter((node) => node.status === 'online').length
  const offline = nodes.data?.filter((node) => node.status === 'offline').length

  /** 节点列；device 只做截断展示，完整 JSON 通过 title 查看。 */
  const columns: Array<DataTableColumn<NodeView>> = [
    {
      key: 'id',
      header: '节点',
      slot: 'title',
      render: (node) => (
        <div className="flex items-center gap-3">
          <span className="grid size-8 place-items-center rounded-md bg-secondary text-primary">
            <Icon name="server" />
          </span>
          <span className="font-mono" title={node.nodeId}>
            {node.nodeId.slice(0, 12)}…
          </span>
        </div>
      ),
    },
    {
      key: 'type',
      header: '类型',
      render: (node) => <span className="font-mono">{node.nodeType}</span>,
    },
    {
      key: 'status',
      header: '状态',
      slot: 'status',
      render: (node) => <StatusBadge kind="node" status={node.status} />,
    },
    {
      key: 'device',
      header: '设备',
      render: (node) => (
        <span
          className="block truncate font-mono text-xs text-muted-foreground sm:max-w-[25vw]"
          title={node.deviceJson ?? ''}
        >
          {node.deviceJson ?? '—'}
        </span>
      ),
    },
    {
      key: 'updated',
      header: '镜像更新时间',
      slot: 'time',
      render: (node) => <TableTime value={node.updateTime} />,
    },
  ]

  return (
    <div className="space-y-4 xl:space-y-5">
      <PageHeader
        title="节点监控"
        description="查看最近一次同步的节点状态与设备信息"
        actions={<RefreshButton busy={nodes.isFetching} onClick={() => void nodes.refetch()} />}
      />
      <Card className="cluster overflow-hidden before:hidden sm:before:block sm:before:inset-y-0 sm:before:bg-[length:auto_100%]">
        <dl className="grid max-w-[480px] grid-cols-3 divide-x py-6 text-center sm:w-3/5">
          {[
            { label: '节点总数', value: nodes.data?.length },
            { label: '在线节点', value: online },
            { label: '离线节点', value: offline },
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
        <TableToolbar label="节点列表" icon="network" total={nodes.data?.length} />
        {nodes.isLoading ? (
          <LoadingState />
        ) : nodes.isError ? (
          <ErrorState message={nodes.error.message} onRetry={() => void nodes.refetch()} />
        ) : (
          <DataTable
            columns={columns}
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
