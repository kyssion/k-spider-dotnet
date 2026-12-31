import { TableTime, type DataTableColumn } from './DataTable'
import { StatusBadge, type StatusKind } from './StatusBadge'

/** 同名状态在不同业务域有各自的含义，窄屏时徽标统一紧邻标题。 */
export function statusColumn(kind: StatusKind): DataTableColumn<{ status: string }> {
  return {
    key: 'status',
    header: '状态',
    slot: 'status',
    render: (row) => <StatusBadge kind={kind} status={row.status} />,
  }
}

/** 目录同步和节点镜像可指定时间含义，展示格式与任务、渠道保持一致。 */
export function updatedColumn(header = '更新时间'): DataTableColumn<{ updateTime: string }> {
  return {
    key: 'updated',
    header,
    slot: 'time',
    render: (row) => <TableTime value={row.updateTime} />,
  }
}
