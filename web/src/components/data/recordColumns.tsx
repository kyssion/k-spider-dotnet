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

/** 文章与作业使用 updatedAt，其余列表使用 updateTime。保留各自表头，共用相对时间与窄屏位置。 */
export function updatedColumn(
  header = '更新时间',
): DataTableColumn<{ updateTime: string } | { updatedAt: string }> {
  return {
    key: 'updated',
    header,
    slot: 'time',
    render: (row) => <TableTime value={'updatedAt' in row ? row.updatedAt : row.updateTime} />,
  }
}
