import { useState } from 'react'
import { Link } from 'react-router-dom'
import { useListParams } from '../../lib/useListParams'
import { TableTime } from '../../components/data/DataTable'
import { ErrorState } from '../../components/feedback/ErrorState'
import { LoadingState } from '../../components/feedback/LoadingState'
import { Badge } from '../../components/ui/Badge'
import { Button } from '../../components/ui/Button'
import { Card } from '../../components/ui/Card'
import { diagnosisPath } from '../../lib/diagnostics'
import { jobParams, type operationAlerts } from './diagnostics'
import type { useOperations } from './queries'

/** 告警跳转和渠道诊断共用核对后的目标，查看作业时只更新作业筛选。 */
interface Props {
  query: ReturnType<typeof useOperations>
  alerts: ReturnType<typeof operationAlerts>
  onJob: (id: number) => void
}

/** 多个诊断字段共用绝对时间，便于核对数据库记录。
 * @param value 服务端记录的时刻。
 * @returns 以控制台时区显示的绝对时间。
 */
function absoluteTime(value: string) {
  return <TableTime value={value} absolute />
}

/** 保留筛选意图，监控失败时不把过期的快照显示为正常。 */
export function OperationsSummary({ query, alerts, onJob }: Props) {
  const params = useListParams()
  const [level, setLevel] = useState('')
  if (query.isError)
    return <ErrorState message={query.error.message} onRetry={() => void query.refetch()} />
  const data = query.data
  if (!data) return <LoadingState />
  const visible = data.alertItems && level ? alerts.filter((a) => a.severity === level) : alerts
  // 从服务端取可执行队列的最早等待项，避免分页或用户筛选隐藏停滞的重放。
  const ready = data.oldestReadyReplay
  // 心跳只证明进程在工作，成功产出和换版等待使用各自的数据库时间。
  const cycle = data.incremental
  return (
    <>
      <section aria-label="运行指标" className="grid grid-cols-2 gap-3 md:grid-cols-4 xl:gap-5">
        {[
          ['在线采集节点', data.onlineNodes],
          ['上轮可执行待办', data.pending ?? '—'],
          ['失败文章', data.failedArticles],
          ['待处理重放', data.queuedJobs],
          ['重放等待重试', data.retryingJobs],
          ['暂停重放', data.pausedJobs],
          ['当前待加工原文', data.waitingArticles],
          ['不支持的原文', data.unsupportedDetails],
          ['增量拒写', data.incrementalFaults ?? '—'],
          ['新稿或变更', cycle?.freshPending ?? '—'],
          ['换版待办', cycle?.upgradePending ?? '—'],
          ['到期重试', cycle?.retryPending ?? '—'],
        ].map(([name, value]) => (
          <Card key={name} className="p-4">
            <p className="text-sm text-muted-foreground">{name}</p>
            <p className="text-xl font-semibold">{value}</p>
          </Card>
        ))}
      </section>
      <Card>
        <div className="panel-head">
          <h2 className="panel-title">
            运行告警{' '}
            <Badge tone={data.alerts.length ? 'warning' : 'success'}>
              {data.alerts.length ? data.alerts.length + ' 项' : '正常'}
            </Badge>
          </h2>
          {data.alertItems && data.alerts.length > 0 && (
            <select
              aria-label="告警级别"
              className="appearance-auto pr-3"
              value={level}
              onChange={(e) => setLevel(e.target.value)}
            >
              <option value="">全部级别</option>
              <option value="critical">紧急</option>
              <option value="warning">提醒</option>
            </select>
          )}
          <span className="text-sm text-muted-foreground">
            最近周期加工 {data.lastCycleAt ? absoluteTime(data.lastCycleAt) : '尚无记录'}
          </span>
        </div>
        <div className="flex flex-wrap gap-3 p-4 text-sm">
          {[
            ['最早可执行文章', cycle?.oldestReadyAt],
            ['换版积压起点', cycle?.upgradeSince],
            ['最近增量成功', cycle?.lastSuccessAt],
          ].map(([label, value]) => (
            <span key={label}>
              {label} {value ? absoluteTime(value) : '—'}
            </span>
          ))}
        </div>
        {data.oldestQueuedAt && (
          <p className="p-4 text-sm">最早排队 {absoluteTime(data.oldestQueuedAt)}</p>
        )}
        {ready && (
          <div className="flex flex-wrap items-center gap-3 p-4 text-sm">
            <Button variant="outline" size="sm" onClick={() => onJob(ready.id)}>
              查看重放 #{ready.id}
            </Button>
            <span>可执行等待起点 {absoluteTime(ready.readySince)}</span>
            <span>{ready.lastId ? '游标 #' + ready.lastId : '尚未推进'}</span>
            <span>
              最近推进 {ready.lastProgressAt ? absoluteTime(ready.lastProgressAt) : '暂无记录'}
            </span>
          </div>
        )}
        {data.alerts.length > 0 && (
          <ul className="space-y-2 p-4 text-sm">
            {!visible.length && <li>当前级别无告警</li>}
            {visible.map(({ key, severity, message, task, id, conflicts, source, job }) => (
              <li key={key} className="flex flex-wrap items-center gap-2 break-all">
                {severity &&
                  (severity === 'critical' ? (
                    <Badge tone="danger">紧急</Badge>
                  ) : (
                    <Badge tone="warning">提醒</Badge>
                  ))}
                {job ? (
                  <Link
                    className="panel-link"
                    to={'?' + jobParams(params, { id: String(job) }) + '#jobs'}
                  >
                    {message}
                  </Link>
                ) : task ? (
                  <Link className="panel-link" to={'/tasks?task=' + task}>
                    {message}
                  </Link>
                ) : id ? (
                  <Link className="panel-link" to={diagnosisPath(id, params)}>
                    {message}
                  </Link>
                ) : (
                  message
                )}
                {source && (
                  <Link
                    className="panel-link"
                    to={'/raw-data/sources/' + source + '?channelId=' + id}
                  >
                    资源 #{source}
                  </Link>
                )}
                {conflicts.map((value) => (
                  <Link key={value} className="panel-link" to={'/tasks?task=' + value}>
                    核对任务 #{value}
                  </Link>
                ))}
              </li>
            ))}
          </ul>
        )}
        {data.pausedJobs > 0 && (
          <div className="p-4">
            <Link
              className="panel-link"
              to={'?' + jobParams(params, { kind: 'replay', status: 'paused' })}
            >
              查看暂停作业
            </Link>
          </div>
        )}
        {data.failedArticles > 0 && (
          <div className="p-4">
            <Link className="panel-link" to="/articles?status=failed">
              排查失败文章
            </Link>
          </div>
        )}
      </Card>
    </>
  )
}
