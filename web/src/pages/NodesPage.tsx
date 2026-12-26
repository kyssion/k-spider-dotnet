import { Link } from 'react-router-dom'
import { useAdapterCatalog } from '../features/channels/queries'
import { nodeTasksPath } from '../lib/diagnostics'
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
  // 能力目录来自当前连接。它和持久镜像可能在不同时间更新，保留两边独有的节点。
  const catalog = useAdapterCatalog()
  const live = catalog.isError ? undefined : catalog.data
  // 负载表含未报能力的连接。旧服务只有执行节点时保持原展示，不能凭镜像补出实时值。
  const capabilities = new Map(live?.executionNodes?.map((n) => [n.nodeId, n]))
  const connections = live?.nodeLoads ?? live?.executionNodes ?? []
  const adapters = new Map<string, string[]>()
  for (const item of live?.items ?? []) {
    for (const id of item.supportingNodeIds ?? []) {
      const codes = adapters.get(id) ?? []
      codes.push(item.code)
      adapters.set(id, codes)
    }
  }
  // 只汇总接口明确返回的镜像状态，不能把未来新增状态推断为离线。
  const mirror = nodes.isError ? undefined : nodes.data
  const online = mirror?.filter((node) => node.status === 'online').length
  const offline = mirror?.filter((node) => node.status === 'offline').length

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
    {
      key: 'tasks',
      header: '排查',
      slot: 'actions',
      render: (node) => (
        <Link className="panel-link" to={nodeTasksPath(node.nodeId)}>
          查看任务
        </Link>
      ),
    },
  ]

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
              <DataTable<(typeof connections)[number]>
                rows={connections}
                rowKey={(n) => n.nodeId}
                ariaLabel="采集连接能力"
                emptyTitle={live.onlineCount ? '暂无能力上报' : '暂无在线采集节点'}
                columns={[
                  {
                    key: 'id',
                    header: '连接节点',
                    slot: 'title',
                    render: (n) => (
                      <span className="block sm:max-w-[22vw] font-mono text-xs break-all whitespace-normal">
                        {n.nodeId}
                      </span>
                    ),
                  },
                  {
                    key: 'load',
                    header: '实时负载',
                    render: (n) =>
                      'runningTasks' in n ? (
                        <div className="space-y-1">
                          <div>
                            {n.runningTasks} / {n.maxInFlight}{' '}
                            {n.runningTasks >= n.maxInFlight && (
                              <span className="text-warning">已达上限</span>
                            )}
                          </div>
                          <meter
                            className="block"
                            aria-label="心跳在跑数"
                            min={0}
                            max={n.maxInFlight}
                            high={n.maxInFlight - 0.5}
                            optimum={0}
                            value={Math.min(n.runningTasks, n.maxInFlight)}
                            aria-valuetext={n.runningTasks + ' / ' + n.maxInFlight}
                          />
                          <TableTime value={n.lastSeen} />
                        </div>
                      ) : (
                        '未提供'
                      ),
                  },
                  {
                    key: 'version',
                    header: '执行版本',
                    render: (n) =>
                      capabilities.has(n.nodeId)
                        ? 'v' + capabilities.get(n.nodeId)?.executionVersion
                        : '未上报',
                  },
                  {
                    key: 'codes',
                    header: '已匹配目录的适配器',
                    render: (n) => (
                      <div className="space-y-1">
                        {adapters.get(n.nodeId)?.map((code) => (
                          <p key={code}>
                            <Link
                              className="panel-link"
                              to={'/adapters?code=' + encodeURIComponent(code)}
                            >
                              {code}
                            </Link>
                          </p>
                        )) ?? '—'}
                      </div>
                    ),
                  },
                  {
                    key: 'hosts',
                    header: '允许域名',
                    render: (n) => (
                      <div className="break-all whitespace-normal">
                        {(capabilities.get(n.nodeId)?.allowedHosts.join('、') ?? '未上报') || '无'}
                      </div>
                    ),
                  },
                  {
                    key: 'tasks',
                    header: '排查',
                    slot: 'actions',
                    render: (n) => (
                      <Link className="panel-link" to={nodeTasksPath(n.nodeId)}>
                        查看任务
                      </Link>
                    ),
                  },
                ]}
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
