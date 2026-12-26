import { useEffect, useRef } from 'react'
import { Link, useLocation, useNavigate, useSearchParams } from 'react-router-dom'
import type { ChannelHealth } from '../../api/endpoints/operations'
import { StatusBadge } from '../../components/data/StatusBadge'
import { DataTable, TableTime, TableToolbar } from '../../components/data/DataTable'
import { Pagination } from '../../components/data/Pagination'
import { Badge } from '../../components/ui/Badge'
import { Button } from '../../components/ui/Button'
import { Card } from '../../components/ui/Card'
import { Input } from '../../components/ui/Input'
import { Select } from '../../components/ui/Select'
import { channelPage } from './diagnostics'

// 旧报告按原有页码和完成标记展示，未知提交需要先核对入库结果。
const listStopLabels = {
  completed: '列表完成',
  scan_limit: '扫描触顶',
  read_error: '读取失败',
  parse_error: '解析失败',
  write_error: '写入已回滚',
  unknown: '写入结果待核对',
}

/** 任务定位只使用已确认的编号，复核入口可附带状态。
 * @param id 调度记录编号。
 * @param label 可选的告警或复核文案。
 * @returns 指向任务详情的入口。
 */
function taskLink(id: number, label = '任务 #' + id) {
  if (!Number.isSafeInteger(id) || id < 1) return '任务编号无效'
  return (
    <Link className="panel-link" to={'/tasks?task=' + id}>
      {label}
    </Link>
  )
}

/** 诊断范围只影响渠道快照，全局告警和作业保留原有口径。 */
interface Props {
  /** 服务端一次返回的完整渠道清单。 */
  channels: ChannelHealth[]
  /** 当前告警能够明确定位的渠道。 */
  alerted: Set<number>
}

/** 渠道诊断支持从告警、任务和渠道详情进入，定时刷新不抢走阅读位置。 */
export function ChannelDiagnostics({ channels, alerted }: Props) {
  const [params] = useSearchParams()
  const navigate = useNavigate()
  const location = useLocation()
  const section = useRef<HTMLElement>(null)
  const name = params.get('channel') ?? ''
  const scope = params.get('scope') ?? ''
  const result = channelPage(channels, params, alerted)
  // 数据异步到达时浏览器可能已经错过锚点，按本次导航重新定位。
  useEffect(() => {
    if (location.hash === '#diagnostics') {
      section.current?.focus({ preventScroll: true })
      section.current?.scrollIntoView?.({ block: 'start' })
    }
  }, [location])
  /** 只替换渠道筛选，清空条件或切换范围时回到第一页。 */
  function apply(channel: string, scope: string, page = 1) {
    const next = new URLSearchParams(params)
    for (const [key, value] of Object.entries({
      channel,
      scope,
      channelPage: page > 1 ? String(page) : '',
    })) {
      if (value) next.set(key, value)
      else next.delete(key)
    }
    navigate('?' + next + '#diagnostics')
  }
  return (
    <section
      className="scroll-mt-4 rounded-lg"
      aria-label="渠道诊断"
      id="diagnostics"
      tabIndex={-1}
      ref={section}
    >
      <Card>
        <TableToolbar icon="layers" label="渠道新鲜度与保留期预览" total={result.total} />
        <form
          key={JSON.stringify([name, scope])}
          className="flex flex-wrap items-end gap-3 border-t px-4 pt-4"
          onSubmit={(event) => {
            event.preventDefault()
            const fields = new FormData(event.currentTarget)
            apply(String(fields.get('channel')).trim(), String(fields.get('scope')))
          }}
        >
          <Input name="channel" label="渠道名称或 #编号" defaultValue={name} />
          <Select label="排查范围" name="scope" defaultValue={scope}>
            <option value="">全部渠道</option>
            <option value="attention">待核对</option>
            <option value="pending">有待回填</option>
            <option value="expired">有到期资源</option>
          </Select>
          <Button type="submit">筛选渠道</Button>
          <Button variant="outline" type="reset" onClick={() => apply('', '')}>
            清空渠道条件
          </Button>
        </form>
        <p className="px-4 py-3 text-sm text-muted-foreground">
          待核对包括渠道告警、采集异常和回填受阻。到期影响仅供预览，数据继续保留。
        </p>
        <DataTable
          ariaLabel="保留期预览"
          rows={result.items}
          rowKey={(c) => c.channelId}
          emptyTitle={channels.length ? '没有匹配的渠道' : '暂无渠道'}
          columns={[
            {
              key: 'name',
              header: '渠道',
              slot: 'title',
              render: (c) => (
                <div className="space-y-1.5">
                  <Link
                    className="panel-link max-w-48 break-all whitespace-normal"
                    to={'/channels/' + c.channelId}
                  >
                    {c.name} #{c.channelId}
                  </Link>
                  <div className="flex flex-wrap gap-2">
                    <Link className="panel-link" to={'/raw-data?channelId=' + c.channelId}>
                      浏览资源
                    </Link>
                    <Link className="panel-link" to={'/articles?channelId=' + c.channelId}>
                      查看文章
                    </Link>
                  </div>
                  <div className="flex flex-wrap gap-1">
                    {c.repeatedFailure && <Badge tone="danger">连续采集失败</Badge>}
                    {c.stale && <Badge tone="warning">已过期</Badge>}
                    {c.noNewData && !c.stale && <Badge tone="warning">长期无新增</Badge>}
                  </div>
                  {c.inactiveTaskId && (
                    <p>{taskLink(c.inactiveTaskId, '无进展 #' + c.inactiveTaskId)}</p>
                  )}
                  {c.abandonedTaskId && (
                    <p>{taskLink(c.abandonedTaskId, '已放弃 #' + c.abandonedTaskId)}</p>
                  )}
                </div>
              ),
            },
            {
              key: 'latest',
              header: '最近任务',
              render: (c) =>
                c.latestTaskId ? (
                  <div className="space-y-1">
                    {taskLink(c.latestTaskId)}{' '}
                    {c.latestTaskStatus && <StatusBadge kind="task" status={c.latestTaskStatus} />}
                    {c.latestTaskAt && <p>{<TableTime value={c.latestTaskAt} absolute />}</p>}
                    {c.latestTaskError && (
                      <p className="max-w-48 break-all whitespace-normal">{c.latestTaskError}</p>
                    )}
                  </div>
                ) : (
                  '—'
                ),
            },
            {
              key: 'production',
              header: '最近采集产出',
              render: (c) =>
                c.reportTaskId ? (
                  <div className="space-y-1">
                    {taskLink(c.reportTaskId)}
                    {typeof c.completedPages === 'number' && (
                      <p>
                        本次已完成 {c.completedPages} 页 ·{' '}
                        {typeof c.failedPage === 'number' ? (
                          <Badge tone="warning">
                            第 {c.failedPage} 页
                            {c.listStopReason ? listStopLabels[c.listStopReason] : '失败'}
                          </Badge>
                        ) : c.listStopReason ? (
                          listStopLabels[c.listStopReason]
                        ) : c.listComplete ? (
                          '列表完成'
                        ) : (
                          '列表未完成'
                        )}
                      </p>
                    )}
                    <p>
                      发现 {c.discovered} · 去重后 {c.uniqueLinks} · 写入 {c.listed}
                    </p>
                    <div className="flex flex-wrap items-center gap-1">
                      {c.unlisted > 0 ? (
                        <Badge tone="warning">未保存 {c.unlisted}</Badge>
                      ) : (
                        <span>未保存 {c.unlisted ?? '—'}</span>
                      )}
                      {c.discoveryLimitStreak > 0 && (
                        <Badge tone="warning">列表连续触顶 {c.discoveryLimitStreak} 轮</Badge>
                      )}
                      {c.scanCapped && <Badge tone="warning">已达扫描上限</Badge>}
                    </div>
                    <p>
                      新增详情 {c.added} · 覆盖 {c.updated}
                    </p>
                  </div>
                ) : (
                  '—'
                ),
            },
            {
              key: 'backfill',
              header: '待回填',
              render: (c) => (
                <div>
                  {c.pendingDetails ?? '—'}
                  {c.oldestPendingAt && (
                    <p>最早待办 {<TableTime value={c.oldestPendingAt} absolute />}</p>
                  )}
                  {[
                    ['重试时间', c.invalidRetryDetails, c.invalidRetrySourceId],
                    ['失败计数', c.invalidFailureCountDetails, c.invalidFailureCountSourceId],
                  ].map(([name, count, id]) =>
                    count ? (
                      <p key={name}>
                        {typeof id === 'number' && Number.isSafeInteger(id) && id > 0 ? (
                          <Link
                            className="panel-link"
                            to={'/raw-data/sources/' + id + '?channelId=' + c.channelId}
                          >
                            {name}异常 {count} 条 · 资源 #{id}
                          </Link>
                        ) : (
                          name + '异常 ' + count + ' 条'
                        )}
                      </p>
                    ) : null,
                  )}
                  {!!c.retryingDetails && <p>内容退避 {c.retryingDetails}</p>}
                  {!!c.isolatedDetails && <p>存储隔离 {c.isolatedDetails}</p>}
                  {c.blockedDetails > 0 && (
                    <Badge tone="warning">等待兼容节点 {c.blockedDetails}</Badge>
                  )}
                </div>
              ),
            },
            {
              key: 'times',
              header: '采集时间',
              render: (c) => (
                <div>
                  {(
                    [
                      'lastAttemptAt',
                      'lastSuccessfulRoundAt',
                      'lastSourceAt',
                      'lastSuccessAt',
                      'lastAddedAt',
                    ] as const
                  ).map((key, i) => (
                    <p key={key}>
                      {['最近尝试', '最近成功轮次', '最近资源', '最近成功详情', '最近新增详情'][i]}{' '}
                      {c[key] ? <TableTime value={c[key]} /> : '—'}
                    </p>
                  ))}
                </div>
              ),
            },
            {
              key: 'retention',
              header: '保留期',
              render: (c) => (
                <div>
                  {c.retentionDays ? c.retentionDays + ' 天' : '永久'}
                  <p>到期资源 {c.expiredSources}</p>
                  <p>
                    <span>相关详情</span> {c.affectedDetails}
                  </p>
                  <p>相关文章 {c.affectedArticles}</p>
                </div>
              ),
            },
          ]}
        />
        {result.total > result.pageSize && (
          <Pagination {...result} onPageChange={(page) => apply(name, scope, page)} />
        )}
      </Card>
    </section>
  )
}
