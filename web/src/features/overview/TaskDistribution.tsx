import { useState } from 'react'
import { Link } from 'react-router-dom'
import type { OverviewResponse } from '../../api/types'
import { Card } from '../../components/ui/Card'
import { Icon } from '../../components/ui/Icon'
import { formatNumber } from '../../lib/format'
import { getTaskStatus, TASK_STATUSES } from '../../lib/status'

/** 同一状态在环图和图例中固定用色，不能因后端返回顺序而换色。 */
const COLORS: Record<string, string> = {
  pushing: 'var(--chart-4)',
  pushed: 'var(--violet)',
  running: 'var(--chart-1)',
  success: 'var(--chart-2)',
  push_failed: 'var(--chart-3)',
  run_failed: 'var(--chart-5)',
  abandoned: '#919bb1',
  cancelled: '#bec8d9',
}

/** 仅用真实计数计算色段；零任务或无快照时显示中性底环。 */
function ringStyle(segments: Array<{ count: number; color: string }>, total: number) {
  if (!total) return 'var(--track)'
  let offset = 0
  const visible = segments.filter(({ count }) => count > 0)
  if (visible.length === 1) return visible[0].color
  const stops = visible.map(({ count, color }) => {
    const start = offset
    offset += (count / total) * 100
    return `${color} ${start}% ${offset}%`
  })
  return stops.length ? `conic-gradient(${stops.join(',')})` : 'var(--track)'
}

/** 圆心空间有限，六位数起用中文短单位，完整读数仍在图例和指标卡中。 */
function centerText(value?: number) {
  if (value === undefined) return '—'
  return value < 100_000
    ? formatNumber(value)
    : new Intl.NumberFormat('zh-CN', {
        notation: 'compact',
        useGrouping: false,
        maximumFractionDigits: 1,
      }).format(value)
}

/** 快照缺失时计数为占位符；只有成功返回的空快照才显示 0。 */
export function TaskDistribution({ tasks }: { tasks?: OverviewResponse['tasks'] }) {
  const [active, setActive] = useState<string | null>(null)
  const statuses = new Set([...TASK_STATUSES, ...Object.keys(tasks?.byStatus ?? {})])
  const segments = Array.from(statuses, (status) => ({
    status,
    label: getTaskStatus(status).label,
    count: tasks?.byStatus[status] ?? 0,
    color: COLORS[status] ?? 'var(--muted-foreground)',
  }))
  const selected = segments.find(({ status }) => status === active)
  const center = centerText(tasks ? (selected?.count ?? tasks.total) : undefined)

  return (
    <Card className="flex flex-col">
      <div className="panel-head">
        <h2 className="panel-title">
          <Icon name="chart" />
          任务状态分布
        </h2>
        <Link className="panel-link" to="/tasks">
          查看全部
          <Icon name="arrow-right" />
        </Link>
      </div>
      <div className="grid flex-1 items-center justify-items-center gap-5 px-4 pt-2 pb-5 min-[480px]:grid-cols-[34%_1fr] sm:px-5 xl:gap-x-8 xl:px-8 roomy:pt-3 roomy:pb-6">
        <div
          className="task-ring"
          aria-hidden="true"
          style={{ background: ringStyle(segments, tasks?.total ?? 0) }}
        >
          <div className="flex size-[76%] flex-col items-center justify-center rounded-full bg-card">
            <span
              className={`max-w-[95%] truncate font-semibold tracking-tight ${center.length > 6 ? 'text-xl' : 'text-[26px] roomy:text-3xl'}`}
            >
              {center}
            </span>
            <span className="text-xs text-muted-foreground">{selected?.label ?? '全部任务'}</span>
          </div>
        </div>
        <div className="@container grid w-full grid-cols-2 gap-x-3 gap-y-1 xl:gap-x-6 roomy:gap-y-2">
          {segments.map(({ status, label, count, color }) => (
            <Link
              key={status}
              to={`/tasks?status=${encodeURIComponent(status)}`}
              className="flex flex-wrap items-center gap-x-1.5 rounded-md py-1.5 text-xs hover:bg-muted focus-visible:bg-muted @[270px]:gap-x-2 @[270px]:px-1 @[270px]:text-[13px] roomy:py-2 roomy:text-sm"
              onMouseEnter={() => setActive(status)}
              onMouseLeave={() => setActive(null)}
              onFocus={() => setActive(status)}
              onBlur={() => setActive(null)}
            >
              <span className="size-2 shrink-0 rounded-full" style={{ background: color }} />
              <span className="text-muted-foreground">{label}</span>
              <span className="ml-auto font-semibold">{tasks ? formatNumber(count) : '—'}</span>
            </Link>
          ))}
        </div>
      </div>
    </Card>
  )
}
