import { useState } from 'react'
import { Link, useSearchParams } from 'react-router-dom'
import { PageHeader } from '../components/layout/PageHeader'
import { Card } from '../components/ui/Card'
import { Button } from '../components/ui/Button'
import { Dialog } from '../components/ui/Dialog'
import { DataTable, type DataTableColumn } from '../components/data/DataTable'
import { Pagination } from '../components/data/Pagination'
import { StatusBadge } from '../components/data/StatusBadge'
import { ErrorState } from '../components/feedback/ErrorState'
import { LoadingState } from '../components/feedback/LoadingState'
import { CategoryTree } from '../features/channels/CategoryTree'
import { scheduleSummary } from '../features/channels/schedule'
import {
  useChannelCategories,
  useChannels,
  usePauseChannel,
  useResumeChannel,
} from '../features/channels/queries'
import { formatDateTime } from '../lib/dates'
import { usePreferences } from '../stores/preferences'
import type { ChannelView } from '../api/types'

/** 服务端分页固定页大小；admin 对 pageSize 有上限保护。 */
const PAGE_SIZE = 20

/**
 * 渠道列表页。
 *
 * 分类树 + 状态筛选与页码放在 URL，刷新/回退可恢复；暂停需二次确认，
 * 恢复直接执行；成功后失效渠道查询。
 */
export function ChannelsPage() {
  const [searchParams, setSearchParams] = useSearchParams()
  const timeZone = usePreferences((state) => state.timeZone)
  const page = positiveInt(searchParams.get('page'), 1)
  const status = searchParams.get('status') ?? undefined
  const categoryId = positiveIntOrNull(searchParams.get('category'))
  const channels = useChannels({
    page,
    pageSize: PAGE_SIZE,
    status,
    categoryId: categoryId ?? undefined,
  })
  const categories = useChannelCategories()
  const pause = usePauseChannel()
  const resume = useResumeChannel()
  const [actionError, setActionError] = useState<string | null>(null)
  // 待确认暂停的渠道；null 表示对话框关闭。
  const [pauseTarget, setPauseTarget] = useState<ChannelView | null>(null)

  /** 更新 URL 参数；非页码筛选变化时回到第一页，避免越界空页。 */
  function updateParam(key: string, value: string | null) {
    const next = new URLSearchParams(searchParams)
    if (!value) {
      next.delete(key)
    } else {
      next.set(key, value)
    }
    if (key !== 'page') {
      next.delete('page')
    }
    setSearchParams(next)
  }

  /** 二次确认后暂停渠道；失败保留对话框与错误信息。 */
  async function confirmPause() {
    if (!pauseTarget) {
      return
    }
    setActionError(null)
    try {
      await pause.mutateAsync(pauseTarget.id)
      setPauseTarget(null)
    } catch (error) {
      setActionError(error instanceof Error ? error.message : '暂停失败')
    }
  }

  /** 恢复直接执行（规格只要求暂停二次确认）；错误保留在页面内。 */
  async function resumeChannel(channel: ChannelView) {
    setActionError(null)
    try {
      await resume.mutateAsync(channel.id)
    } catch (error) {
      setActionError(error instanceof Error ? error.message : '恢复失败')
    }
  }

  /** 渠道列；适配器与写入模式用等宽字体，便于运营核对配置。 */
  const columns: Array<DataTableColumn<ChannelView>> = [
    {
      key: 'name',
      header: '渠道',
      render: (channel) => (
        <Link
          to={`/channels/${channel.id}`}
          className="font-medium hover:text-primary hover:underline"
        >
          {channel.channelName}
        </Link>
      ),
    },
    {
      key: 'id',
      header: 'ID',
      render: (channel) => <span className="font-mono text-xs">#{channel.id}</span>,
    },
    {
      key: 'source',
      header: '列表适配器',
      render: (channel) => <Mono>{channel.sourceAdapter}</Mono>,
    },
    {
      key: 'detail',
      header: '详情适配器',
      render: (channel) => <Mono>{channel.detailAdapter}</Mono>,
    },
    {
      key: 'write',
      header: '写入',
      render: (channel) => <BadgeText>{channel.writeMode}</BadgeText>,
    },
    {
      key: 'retention',
      header: '保留',
      render: (channel) => (
        <span className="text-xs text-muted-foreground">
          {channel.retentionDays === null ? '永久' : `${channel.retentionDays} 天`}
        </span>
      ),
    },
    {
      key: 'schedule',
      header: '调度',
      render: (channel) => (
        <span className="text-xs text-muted-foreground" title={channel.scheduleJson}>
          {scheduleSummary(channel.scheduleJson)}
        </span>
      ),
    },
    {
      key: 'status',
      header: '状态',
      render: (channel) => <StatusBadge kind="channel" status={channel.status} />,
    },
    {
      key: 'updated',
      header: '更新时间',
      render: (channel) => (
        <span className="text-xs text-muted-foreground">
          {formatDateTime(channel.updateTime, timeZone)}
        </span>
      ),
    },
    {
      key: 'actions',
      header: '操作',
      render: (channel) =>
        channel.status === 'active' ? (
          <Button
            size="sm"
            variant="outline"
            disabled={pause.isPending || resume.isPending}
            onClick={() => setPauseTarget(channel)}
          >
            暂停
          </Button>
        ) : channel.status === 'paused' ? (
          <Button
            size="sm"
            variant="secondary"
            disabled={pause.isPending || resume.isPending}
            onClick={() => void resumeChannel(channel)}
          >
            恢复
          </Button>
        ) : (
          <span className="text-xs text-muted-foreground">—</span>
        ),
    },
  ]

  return (
    <div className="space-y-4">
      <PageHeader
        title="渠道"
        description="管理数据渠道、适配器与调度状态。"
        actions={
          <Button variant="outline" size="sm" onClick={() => void channels.refetch()}>
            刷新
          </Button>
        }
      />

      <div className="grid gap-4 lg:grid-cols-[220px_minmax(0,1fr)]">
        <Card className="h-fit p-2">
          {categories.isLoading ? (
            <LoadingState label="正在加载分类…" />
          ) : categories.isError ? (
            <ErrorState
              message={categories.error.message}
              onRetry={() => void categories.refetch()}
            />
          ) : (
            <CategoryTree
              categories={categories.data ?? []}
              selectedId={categoryId}
              onSelect={(id) => updateParam('category', id === null ? null : String(id))}
            />
          )}
        </Card>

        <Card>
          <div className="flex flex-wrap items-center gap-2 border-b p-3">
            <label className="text-xs text-muted-foreground" htmlFor="channel-status">
              状态
            </label>
            <select
              id="channel-status"
              value={status ?? ''}
              onChange={(event) => updateParam('status', event.target.value || null)}
              className="h-8 rounded-md border bg-background px-2 text-xs"
            >
              <option value="">全部</option>
              <option value="active">启用</option>
              <option value="paused">暂停</option>
              <option value="retired">退役</option>
            </select>
            {actionError ? <span className="text-xs text-destructive">{actionError}</span> : null}
          </div>

          {channels.isLoading ? (
            <LoadingState />
          ) : channels.isError ? (
            <ErrorState message={channels.error.message} onRetry={() => void channels.refetch()} />
          ) : (
            <>
              <DataTable
                columns={columns}
                rows={channels.data?.items ?? []}
                rowKey={(channel) => channel.id}
                emptyTitle="没有符合条件的渠道"
                ariaLabel="渠道列表"
              />
              <Pagination
                page={channels.data?.page ?? page}
                pageSize={channels.data?.pageSize ?? PAGE_SIZE}
                total={channels.data?.total ?? 0}
                onPageChange={(nextPage) => updateParam('page', String(nextPage))}
              />
            </>
          )}
        </Card>
      </div>

      <Dialog
        open={pauseTarget !== null}
        title={pauseTarget ? `暂停渠道「${pauseTarget.channelName}」` : '暂停渠道'}
        onClose={() => setPauseTarget(null)}
        footer={
          <>
            <Button variant="ghost" onClick={() => setPauseTarget(null)}>
              取消
            </Button>
            <Button variant="danger" loading={pause.isPending} onClick={() => void confirmPause()}>
              确认暂停
            </Button>
          </>
        }
      >
        <div className="space-y-2 text-sm">
          <p>暂停后调度不再为该渠道派发新任务；已在跑的任务不会被隐式取消。</p>
          {actionError ? <p className="text-xs text-destructive">{actionError}</p> : null}
        </div>
      </Dialog>
    </div>
  )
}

/** 等宽文本；用于 adapter/write_mode 等配置值。 */
function Mono({ children }: { children: string }) {
  return <span className="font-mono text-xs text-muted-foreground">{children}</span>
}

/** 轻量配置徽标；不引入额外 Badge 变体。 */
function BadgeText({ children }: { children: string }) {
  return (
    <span className="rounded bg-muted px-1.5 py-0.5 font-mono text-[11px] text-muted-foreground">
      {children}
    </span>
  )
}

/** 解析正整数 URL 参数；非法值回退默认页，避免 NaN 请求。 */
function positiveInt(value: string | null, fallback: number): number {
  const parsed = Number(value)
  return Number.isInteger(parsed) && parsed > 0 ? parsed : fallback
}

/** 解析可选正整数 URL 参数；缺失或非法返回 null（不限分类）。 */
function positiveIntOrNull(value: string | null): number | null {
  if (value === null) {
    return null
  }
  const parsed = Number(value)
  return Number.isInteger(parsed) && parsed > 0 ? parsed : null
}
