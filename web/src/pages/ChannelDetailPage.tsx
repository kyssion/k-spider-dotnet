import { useState, type ReactNode } from 'react'
import { Link, useParams } from 'react-router-dom'
import type { ChannelView } from '../api/types'
import { Icon } from '../components/ui/Icon'
import { PageHeader } from '../components/layout/PageHeader'
import { Card } from '../components/ui/Card'
import { Button } from '../components/ui/Button'
import { StatusBadge } from '../components/data/StatusBadge'
import { TableTime } from '../components/data/DataTable'
import { ErrorState } from '../components/feedback/ErrorState'
import { LoadingState } from '../components/feedback/LoadingState'
import { useChannel, useResumeChannel, useRunChannel } from '../features/channels/queries'
import { PauseChannelDialog } from '../features/channels/PauseChannelDialog'
import { splitExtra, statsPreset } from '../features/channels/crawl'
import { ExecutionHint } from '../features/channels/CrawlFields'
import { scheduleSummary } from '../features/channels/schedule'
import { diagnosisPath } from '../lib/diagnostics'
import { positiveInt } from '../lib/listParams'
import { formatJson } from '../lib/format'

/**
 * 渠道详情页。
 *
 * 展示配置快照与调度 JSON；暂停需二次确认，恢复直接执行。
 */
export function ChannelDetailPage() {
  const params = useParams()
  // 非法编号走禁用查询分支，避免按舍入后的编号查询和操作其他渠道。
  const id = positiveInt(params.id) ?? 0
  const channel = useChannel(id)

  if (channel.isLoading) {
    return <LoadingState label="正在加载渠道…" />
  }
  if (channel.isError) {
    return <ErrorState message={channel.error.message} onRetry={() => void channel.refetch()} />
  }
  if (!channel.data) {
    return <ErrorState title="渠道不存在" message="该渠道可能已被删除。" />
  }

  // 路由切换可能直接命中缓存。按主键隔离整个操作区，旧确认、错误和迟到的建单回执不能转给下一渠道。
  return <ChannelDetails key={id} data={channel.data} />
}

/** 同一渠道刷新时保留交互状态。data 已经由接口层核对过请求编号。 */
function ChannelDetails({ data }: { data: ChannelView }) {
  const resume = useResumeChannel()
  const run = useRunChannel()
  const [confirmPause, setConfirmPause] = useState(false)
  const { rule } = splitExtra(data.extraJson)
  const crawl = rule ?? (data.sourceAdapter === 'stats.zxfb.list' ? statsPreset : undefined)

  return (
    <div className="space-y-4 xl:space-y-5">
      <PageHeader
        title={data.channelName}
        description={`渠道 #${data.id}`}
        actions={
          <div className="flex flex-wrap items-center gap-5">
            <Link className="panel-link" to="/channels">
              <Icon name="arrow-left" className="h-3.5 w-3.5" />
              返回列表
            </Link>
            <Link className="panel-link" to={diagnosisPath(data.id)}>
              运行诊断
            </Link>
            <Link className="panel-link" to={'/raw-data?channelId=' + data.id}>
              <Icon name="inbox" />
              浏览资源
            </Link>
            {data.status === 'active' && (
              <Button loading={run.isPending} onClick={() => run.mutate(data.id)}>
                <Icon name="play" />
                立即采集
              </Button>
            )}
            {data.status === 'active' ? (
              <Button
                variant="outline"
                disabled={resume.isPending}
                onClick={() => setConfirmPause(true)}
              >
                <Icon name="pause" />
                暂停
              </Button>
            ) : data.status === 'paused' ? (
              <Button loading={resume.isPending} onClick={() => resume.mutate(data.id)}>
                {!resume.isPending && <Icon name="play" />}恢复
              </Button>
            ) : null}
          </div>
        }
      />

      {run.error && (
        <p role="alert" className="text-sm text-destructive">
          {run.error.message}
        </p>
      )}
      {run.data && (
        <p role="status" className="text-sm">
          已创建采集任务{' '}
          <Link className="panel-link" to={'/tasks?task=' + run.data.taskId}>
            查看任务 #{run.data.taskId}
          </Link>
        </p>
      )}
      {resume.error && (
        <p role="alert" className="text-sm text-destructive">
          {resume.error.message}
        </p>
      )}

      <div className="grid items-start gap-4 md:grid-cols-[minmax(0,0.9fr)_minmax(0,1.1fr)] xl:gap-5">
        <Card>
          <div className="panel-head border-b">
            <h2 className="panel-title">
              <Icon name="layers" />
              基本信息
            </h2>
          </div>
          <dl className="divide-y px-5 py-1">
            <Info label="状态" value={<StatusBadge kind="channel" status={data.status} />} />
            <Info
              label="列表适配器"
              value={
                <Link
                  className="panel-link"
                  to={'/adapters?code=' + encodeURIComponent(data.sourceAdapter)}
                >
                  <Mono>{data.sourceAdapter}</Mono>
                </Link>
              }
            />
            <Info
              label="详情适配器"
              value={
                <Link
                  className="panel-link"
                  to={'/adapters?code=' + encodeURIComponent(data.detailAdapter)}
                >
                  <Mono>{data.detailAdapter}</Mono>
                </Link>
              }
            />
            {crawl && (
              <>
                <Info label="列表入口" value={<Mono>{crawl.list_url}</Mono>} />
                <Info
                  label="采集范围"
                  value={`最多 ${crawl.max_pages ?? 1} 页 · ${crawl.batch_limit ? '每轮 ' + crawl.batch_limit + ' 条' : '默认批量'}`}
                />
                <Info
                  label="任务分配"
                  value={
                    <ExecutionHint
                      source={data.sourceAdapter}
                      detail={data.detailAdapter}
                      url={crawl.list_url}
                      host={crawl.detail_host ?? ''}
                    />
                  }
                />
              </>
            )}
            <Info label="写入模式" value={<Mono>{data.writeMode}</Mono>} />
            <Info label="调度间隔" value={scheduleSummary(data.scheduleJson)} />
            <Info
              label="保留期"
              value={data.retentionDays === null ? '永久' : `${data.retentionDays} 天`}
            />
            <Info label="创建时间" value={<TableTime value={data.createTime} absolute />} />
            <Info label="更新时间" value={<TableTime value={data.updateTime} absolute />} />
          </dl>
        </Card>

        <div className="min-w-0 space-y-4 xl:space-y-5">
          <JsonCard title="调度配置" field="schedule" value={data.scheduleJson} />
          <JsonCard title="扩展信息" field="extra" value={data.extraJson} />
        </div>
      </div>

      {confirmPause && <PauseChannelDialog channel={data} onClose={() => setConfirmPause(false)} />}
    </div>
  )
}

/** 详情字段行；label 与 value 分列，宽屏下保持右侧对齐。 */
function Info({ label, value }: { label: string; value: ReactNode }) {
  return (
    <div className="flex items-center justify-between gap-4 py-3.5 text-[13px]">
      <dt className="shrink-0 text-muted-foreground">{label}</dt>
      <dd className="text-right break-all">{value}</dd>
    </div>
  )
}

/** 等宽配置值。 */
function Mono({ children }: { children: string }) {
  return <span className="font-mono text-xs">{children}</span>
}

/** JSON 卡片；只做纯文本展示，不渲染 HTML。 */
function JsonCard({ title, field, value }: { title: string; field: string; value: string }) {
  return (
    <Card className="px-5 pb-5">
      <div className="flex items-center justify-between py-4">
        <h2 className="panel-title">
          <Icon name="code" />
          {title}
        </h2>
        <span className="font-mono text-xs text-muted-foreground">{field}</span>
      </div>
      <pre className="code-block">{formatJson(value)}</pre>
    </Card>
  )
}
