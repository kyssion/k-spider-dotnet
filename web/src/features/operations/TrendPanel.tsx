import { useState } from 'react'
import { Card } from '../../components/ui/Card'
import { ErrorState } from '../../components/feedback/ErrorState'
import { LoadingState } from '../../components/feedback/LoadingState'
import { formatDateTime } from '../../lib/dates'
import { usePreferences } from '../../stores/preferences'
import { useTrends } from './queries'

/** 所有指标取自同一份时序，切换时只更新本地图形和读数。 */
const metrics = {
  alerts: '告警数',
  onlineNodes: '在线采集节点',
  runningTasks: '在跑任务',
  pending: '加工待办',
  failedArticles: '失败文章',
  queuedJobs: '排队重放',
}

/** 收起时卸载查询，后台采样不依赖页面是否打开。 */
export function TrendPanel() {
  const [open, setOpen] = useState(false)
  return (
    <Card className="p-4 text-sm">
      <details onToggle={(e) => setOpen(e.currentTarget.open)}>
        <summary className="cursor-pointer font-semibold">历史趋势</summary>
        {open && <HistoryChart />}
      </details>
    </Card>
  )
}

/** 空时段保留横轴位置，实测零标短线。滑块供键盘与触屏逐点核对。 */
function HistoryChart() {
  const [period, setPeriod] = useState<'7d' | '24h'>('24h')
  const [metric, setMetric] = useState<keyof typeof metrics>('alerts')
  const [bucket, setBucket] = useState<string>()
  const zone = usePreferences((s) => s.timeZone)
  const query = useTrends(period)
  const rows = query.data ?? []
  const values = rows.flatMap((row) => row[metric] ?? [])
  const peak = Math.max(0, ...values)
  // 按时段定位，轮询后不让同一序号悄悄指向另一条记录。默认跟随最近一次采样。
  const index = rows.findIndex((r) => r.bucket === bucket)
  const latest = rows.reduce((last, row, i) => (row.sampledAt ? i : last), -1)
  const position = index < 0 ? latest : index
  const point = rows[position]
  const when = (value: string) => formatDateTime(value, zone)
  const detail =
    point &&
    when(point.sampledAt ?? point.bucket) +
      ' · ' +
      (point.sampledAt ? (point[metric] ?? '未知') : '缺测')
  return (
    <div className="mt-4 space-y-3">
      <div className="flex flex-wrap items-center gap-3">
        <select
          aria-label="趋势窗口"
          className="appearance-auto pr-3"
          value={period}
          onChange={(e) => {
            setBucket(undefined)
            setPeriod(e.target.value === '7d' ? '7d' : '24h')
          }}
        >
          <option value="24h">24 小时 · 每 5 分钟</option>
          <option value="7d">7 天 · 每小时末样本</option>
        </select>
        <select
          aria-label="趋势指标"
          className="appearance-auto pr-3"
          value={metric}
          onChange={(e) => setMetric(e.target.value as keyof typeof metrics)}
        >
          {Object.entries(metrics).map(([key, label]) => (
            <option key={key} value={key}>
              {label}
            </option>
          ))}
        </select>
      </div>
      {query.isError ? (
        <ErrorState message={query.error.message} onRetry={() => void query.refetch()} />
      ) : query.isPending ? (
        <LoadingState />
      ) : latest < 0 ? (
        <p>所选时段暂无巡检样本</p>
      ) : (
        <>
          <div className="flex flex-wrap justify-between gap-2">
            <strong>
              {metrics[metric]} · {detail}
            </strong>
            <span>
              样本峰值 {values.length ? peak : '—'} · 有效读数 {values.length} / {rows.length}
            </span>
          </div>
          <svg
            aria-hidden="true"
            className="w-full text-primary"
            height="112"
            viewBox={'0 0 ' + rows.length + ' 100'}
            preserveAspectRatio="none"
            onPointerMove={(e) => {
              const rect = e.currentTarget.getBoundingClientRect()
              const next = rows[Math.floor(((e.clientX - rect.left) * rows.length) / rect.width)]
              if (next) setBucket(next.bucket)
            }}
          >
            <path
              d={'M0 0H' + rows.length + 'M0 50H' + rows.length + 'M0 100H' + rows.length}
              stroke="currentColor"
              opacity=".14"
            />
            <rect x={position} width="1" height="100" fill="currentColor" opacity=".3" />
            {rows.map((row, i) => {
              const value = row[metric]
              if (typeof value !== 'number') return null
              const height = value === 0 ? 2 : Math.max(4, (100 * value) / peak)
              return (
                <rect
                  key={row.bucket}
                  x={i}
                  y={100 - height}
                  height={height}
                  width="1"
                  fill="currentColor"
                  opacity={position === i ? 1 : 0.75}
                />
              )
            })}
          </svg>
          <input
            type="range"
            className="w-full"
            aria-label="核对时段"
            aria-valuetext={detail}
            min={0}
            max={rows.length - 1}
            value={position}
            onChange={(e) => setBucket(rows[e.target.valueAsNumber].bucket)}
          />
          <div className="flex flex-wrap justify-between gap-2 text-xs text-muted-foreground">
            <span>{when(rows[0].bucket)}</span>
            <span>{when(rows[rows.length - 1].bucket)}</span>
          </div>
          <p className="text-xs text-muted-foreground">
            拖动滑块核对读数。短线为零，空白为缺测或未知。
          </p>
        </>
      )}
    </div>
  )
}
