import { Link } from 'react-router-dom'
import type { NodeView } from '../../api/types'
import { TableTime, type DataTableColumn } from '../../components/data/DataTable'
import { StatusBadge } from '../../components/data/StatusBadge'
import { Icon } from '../../components/ui/Icon'
import { nodeTasksPath } from '../../lib/diagnostics'
import type { connectionRows } from './connections'

// 实时连接和持久镜像都可独立定位任务，跳转无需另一份数据也包含这个节点。
const taskColumn: DataTableColumn<{ nodeId: string }> = {
  key: 'tasks',
  header: '排查',
  slot: 'actions',
  render: (node) => (
    <Link className="panel-link" to={nodeTasksPath(node.nodeId)}>
      查看任务
    </Link>
  ),
}

/** 节点列；device 只做截断展示，完整 JSON 通过 title 查看。 */
export const mirrorColumns: Array<DataTableColumn<NodeView>> = [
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
  taskColumn,
]

/** 未提供负载与已上报零负载分开显示，域名未上报与明确为空也不能混淆。 */
export const connectionColumns: DataTableColumn<ReturnType<typeof connectionRows>[number]>[] = [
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
    render: ({ load: n }) =>
      n ? (
        <div className="space-y-1">
          <div>
            {n.runningTasks} / {n.maxInFlight}{' '}
            {n.runningTasks >= n.maxInFlight && <span className="text-warning">已达上限</span>}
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
    render: (n) => (n.capability ? 'v' + n.capability.executionVersion : '未上报'),
  },
  {
    key: 'codes',
    header: '已匹配目录的适配器',
    render: (n) => (
      <div className="space-y-1">
        {n.codes?.map((code) => (
          <p key={code}>
            <Link className="panel-link" to={'/adapters?code=' + encodeURIComponent(code)}>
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
        {(n.capability?.allowedHosts.join('、') ?? '未上报') || '无'}
      </div>
    ),
  },
  taskColumn,
]
