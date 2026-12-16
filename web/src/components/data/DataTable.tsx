import type { ReactNode } from 'react'
import { cn } from '../../lib/cn'
import { EmptyState } from '../feedback/EmptyState'
import { LoadingState } from '../feedback/LoadingState'
import { Icon, type IconName } from '../ui/Icon'
import { formatNumber } from '../../lib/format'
import { formatDateTime, formatRelative } from '../../lib/dates'
import { usePreferences } from '../../stores/preferences'

/** 服务端列表工具栏；总数未返回时不显示，过滤值由页面 URL 控制。 */
interface TableToolbarProps {
  label: string
  icon: IconName
  total?: number
  filter?: {
    value?: string
    options: string[]
    labelFor: (status: string) => { label: string }
    onChange: (status: string) => void
  }
}

/** 数量使用筛选后的总数而非当前页长度；无筛选能力的列表省略选择框。 */
export function TableToolbar({ label, icon, total, filter }: TableToolbarProps) {
  return (
    <div className="panel-head">
      <div className="panel-title">
        <Icon name={icon} />
        {label}
        {total !== undefined && (
          <span className="rounded-md bg-muted px-2 py-0.5 text-xs font-medium text-muted-foreground">
            {formatNumber(total)}
          </span>
        )}
      </div>
      {filter && (
        <div className="picker">
          <select
            aria-label="状态"
            value={filter.value ?? ''}
            onChange={(event) => filter.onChange(event.target.value)}
            className="text-[13px]"
          >
            <option value="">全部状态</option>
            {filter.options.map((status) => (
              <option key={status} value={status}>
                {filter.labelFor(status).label}
              </option>
            ))}
          </select>
          <Icon name="chevron-down" />
        </div>
      )}
    </div>
  )
}

/** 列表显示相对时间，悬停看本地时间；详情直接展示本地时间，悬停可核对原始 UTC。 */
export function TableTime({ value, absolute = false }: { value: string; absolute?: boolean }) {
  const timeZone = usePreferences((state) => state.timeZone)
  const local = formatDateTime(value, timeZone)
  return (
    <time
      dateTime={value}
      title={absolute ? value : local}
      className={absolute ? undefined : 'text-muted-foreground'}
    >
      {absolute ? local : formatRelative(value)}
    </time>
  )
}

/** 标题列开启窄屏记录布局；普通字段沿用表头，状态紧邻标题，时间和操作排在末尾。 */
export interface DataTableColumn<T> {
  key: string
  header: ReactNode
  render: (row: T) => ReactNode
  className?: string
  slot?: 'title' | 'status' | 'time' | 'actions'
}

/** 表格属性；loading/empty 由组件统一呈现，页面只提供数据。 */
export interface DataTableProps<T> {
  columns: Array<DataTableColumn<T>>
  rows: T[]
  rowKey: (row: T) => string | number
  loading?: boolean
  emptyTitle?: string
  emptyDescription?: string
  onRowClick?: (row: T) => void
  ariaLabel?: string
}

/**
 * 轻量数据表格。
 *
 * 只做展示与行点击，不做排序/虚拟滚动；服务端分页保证单页数据量可控。
 * 行可点击时补 tabIndex 与 Enter/Space 键盘处理，避免只能用鼠标。
 */
export function DataTable<T>({
  columns,
  rows,
  rowKey,
  loading = false,
  emptyTitle = '暂无数据',
  emptyDescription,
  onRowClick,
  ariaLabel,
}: DataTableProps<T>) {
  if (loading) {
    return <LoadingState />
  }

  // 保留一份表格和操作按钮；尺寸变化不重新挂载行，也不丢失键盘焦点。
  const responsive = columns.some((column) => column.slot === 'title')
  return (
    <>
      <div className={cn('overflow-x-auto', rows.length === 0 && 'hidden md:block')}>
        <table
          className={cn('data-table w-full text-left text-[13px]', responsive && 'records')}
          aria-label={ariaLabel}
        >
          <thead className="border-y bg-muted text-xs text-muted-foreground">
            <tr>
              {columns.map((column) => (
                <th
                  key={column.key}
                  scope="col"
                  data-slot={column.slot}
                  className={cn(
                    'whitespace-nowrap px-3 py-3 font-medium first:pl-5 last:pr-5',
                    column.className,
                  )}
                >
                  {column.header}
                </th>
              ))}
            </tr>
          </thead>
          <tbody>
            {rows.map((row) => (
              <tr
                key={rowKey(row)}
                className={cn(
                  'border-t transition-colors hover:bg-muted/60',
                  onRowClick ? 'cursor-pointer focus:bg-accent/60' : undefined,
                )}
                tabIndex={onRowClick ? 0 : undefined}
                onClick={onRowClick ? () => onRowClick(row) : undefined}
                onKeyDown={
                  onRowClick
                    ? (event) => {
                        if (event.key === 'Enter' || event.key === ' ') {
                          event.preventDefault()
                          onRowClick(row)
                        }
                      }
                    : undefined
                }
              >
                {columns.map((column) => (
                  <td key={column.key} data-slot={column.slot} className={column.className}>
                    {responsive && !column.slot && typeof column.header === 'string' && (
                      <span
                        aria-hidden="true"
                        className="shrink-0 text-xs text-muted-foreground sm:hidden"
                      >
                        {column.header}
                      </span>
                    )}
                    {column.render(row)}
                  </td>
                ))}
              </tr>
            ))}
          </tbody>
        </table>
      </div>
      {/* 空态放在滚动区之外，宽表也能在可视范围内居中。 */}
      {rows.length === 0 && <EmptyState title={emptyTitle} description={emptyDescription} />}
    </>
  )
}
