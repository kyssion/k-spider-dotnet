import { useRef, useState } from 'react'
import { Link, useNavigate, useSearchParams } from 'react-router-dom'
import { PageHeader } from '../components/layout/PageHeader'
import { Card } from '../components/ui/Card'
import { Button, RefreshButton } from '../components/ui/Button'
import { Icon } from '../components/ui/Icon'
import {
  DataTable,
  TableTime,
  TableToolbar,
  type DataTableColumn,
} from '../components/data/DataTable'
import { Pagination } from '../components/data/Pagination'
import { StatusBadge } from '../components/data/StatusBadge'
import { ErrorState } from '../components/feedback/ErrorState'
import { LoadingState } from '../components/feedback/LoadingState'
import { ConfigurationDialog, type Editor } from '../features/channels/ConfigurationDialog'
import { CategoryTree } from '../features/channels/CategoryTree'
import { PauseChannelDialog } from '../features/channels/PauseChannelDialog'
import { scheduleSummary } from '../features/channels/schedule'
import { useChannelCategories, useChannels, useResumeChannel } from '../features/channels/queries'
import { getChannelStatus } from '../lib/status'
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
  const navigate = useNavigate()
  const [searchParams, setSearchParams] = useSearchParams()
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
  // 平板和手机收起分类树，标题仍显示 URL 中当前生效的筛选条件。
  const [categoriesOpen, setCategoriesOpen] = useState(false)
  const categoryToggle = useRef<HTMLButtonElement>(null)
  const [editor, setEditor] = useState<Editor | null>(null)
  const selected = categories.data?.find((c) => c.id === categoryId)
  const categoryName = categoryId === null ? '全部渠道' : (selected?.name ?? `分类 #${categoryId}`)
  const resume = useResumeChannel()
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

  /** 渠道列；适配器与写入模式用等宽字体，便于运营核对配置。 */
  const columns: Array<DataTableColumn<ChannelView>> = [
    {
      key: 'name',
      header: '渠道',
      slot: 'title',
      render: (channel) => (
        <Link
          to={`/channels/${channel.id}`}
          className="table-name block hover:text-primary sm:max-w-36 sm:truncate"
          title={channel.channelName}
        >
          {channel.channelName}
          <span className="table-meta">#{channel.id}</span>
        </Link>
      ),
    },
    {
      key: 'status',
      header: '状态',
      slot: 'status',
      render: (channel) => <StatusBadge kind="channel" status={channel.status} />,
    },
    {
      key: 'adapters',
      header: '适配器（列表 / 详情）',
      render: (channel) => (
        <div className="min-w-0 font-mono text-xs leading-5 sm:max-w-44">
          <div className="truncate" title={channel.sourceAdapter}>
            {channel.sourceAdapter}
          </div>
          <div className="truncate text-muted-foreground" title={channel.detailAdapter}>
            {channel.detailAdapter}
          </div>
        </div>
      ),
    },
    {
      key: 'write',
      header: '写入 / 保留',
      render: (channel) => (
        <div className="flex items-baseline gap-2 sm:block">
          <span className="font-mono text-xs">{channel.writeMode}</span>
          <span className="table-meta">
            {channel.retentionDays === null ? '永久' : `${channel.retentionDays} 天`}
          </span>
        </div>
      ),
    },
    {
      key: 'schedule',
      header: '调度',
      render: (channel) => (
        <span title={channel.scheduleJson}>{scheduleSummary(channel.scheduleJson)}</span>
      ),
    },
    {
      key: 'updated',
      header: '更新时间',
      slot: 'time',
      render: (channel) => <TableTime value={channel.updateTime} />,
    },
    {
      key: 'actions',
      header: '操作',
      slot: 'actions',
      render: (channel) => (
        <div className="flex flex-wrap items-center justify-end gap-1">
          {channel.status === 'active' ? (
            <Button
              size="sm"
              variant="outline"
              disabled={resume.isPending}
              onClick={() => {
                resume.reset()
                setPauseTarget(channel)
              }}
            >
              <Icon name="pause" />
              暂停
            </Button>
          ) : channel.status === 'paused' ? (
            <Button
              size="sm"
              variant="secondary"
              disabled={resume.isPending}
              onClick={() => resume.mutate(channel.id)}
            >
              <Icon name="play" />
              恢复
            </Button>
          ) : null}
          {channel.status !== 'retired' && (
            <Button
              size="sm"
              variant="ghost"
              onClick={() => setEditor({ kind: 'channel', item: channel })}
            >
              编辑
            </Button>
          )}
          <Button
            size="sm"
            variant="ghost"
            className="text-destructive"
            onClick={() => setEditor({ kind: 'channel', item: channel, remove: true })}
          >
            删除
          </Button>
        </div>
      ),
    },
  ]

  return (
    <div className="space-y-4 xl:space-y-5">
      <PageHeader
        title="渠道管理"
        description="按分类查看渠道配置与调度状态"
        actions={
          <>
            <Link className="panel-link" to="/adapters">
              <Icon name="code" />
              适配器目录
            </Link>
            <Button
              variant="outline"
              disabled={!categories.data}
              onClick={() => setEditor({ kind: 'category' })}
            >
              新建分类
            </Button>
            <Button disabled={!categories.data} onClick={() => setEditor({ kind: 'channel' })}>
              新建渠道
            </Button>
            <RefreshButton
              busy={channels.isFetching || categories.isFetching}
              onClick={() => {
                void channels.refetch()
                void categories.refetch()
              }}
            />
          </>
        }
      />

      <div className="grid items-start gap-4 lg:grid-cols-[184px_minmax(0,1fr)] xl:grid-cols-[208px_minmax(0,1fr)] xl:gap-5">
        <Card>
          <div className="panel-head hidden border-b lg:flex">
            <div className="panel-title">
              <Icon name="folder" />
              渠道分类
            </div>
          </div>
          <button
            type="button"
            ref={categoryToggle}
            className="panel-head w-full flex-nowrap rounded-lg hover:bg-muted lg:hidden"
            aria-expanded={categoriesOpen || categories.isError}
            disabled={categories.isError}
            aria-controls="channel-categories"
            onClick={() => setCategoriesOpen(!categoriesOpen)}
          >
            <span className="panel-title shrink-0">
              <Icon name="folder" />
              渠道分类
            </span>
            <span className="ml-auto truncate text-sm text-primary">{categoryName}</span>
            {!categories.isError && (
              <Icon
                name="chevron-down"
                className={`shrink-0 transition-transform ${categoriesOpen ? 'rotate-180' : ''}`}
              />
            )}
          </button>
          <div
            id="channel-categories"
            className={
              categoriesOpen || categories.isError ? 'border-t lg:border-0' : 'hidden lg:block'
            }
          >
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
                onSelect={(id) => {
                  updateParam('category', id === null ? null : String(id))
                  if (categoriesOpen) {
                    setCategoriesOpen(false)
                    categoryToggle.current?.focus({ preventScroll: true })
                  }
                }}
              />
            )}
          </div>
          {selected && (
            <div className="flex flex-wrap items-center gap-1 border-t p-3">
              <p className="w-full truncate text-xs text-muted-foreground" title={selected.path}>
                {selected.path}
              </p>
              <Button
                size="sm"
                variant="ghost"
                onClick={() => setEditor({ kind: 'category', item: selected })}
              >
                编辑分类
              </Button>
              <Button
                size="sm"
                variant="ghost"
                className="text-destructive"
                onClick={() => setEditor({ kind: 'category', item: selected, remove: true })}
              >
                删除分类
              </Button>
            </div>
          )}
        </Card>

        <Card className="overflow-hidden">
          <TableToolbar
            label="渠道列表"
            icon="layers"
            total={channels.data?.total}
            filter={{
              value: status,
              options: ['active', 'paused', 'retired'],
              labelFor: getChannelStatus,
              onChange: (value) => updateParam('status', value),
            }}
          />
          {resume.error && (
            <p role="alert" className="px-5 pb-3 text-sm text-destructive">
              {resume.error.message}
            </p>
          )}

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
                emptyTitle={status || categoryId ? '没有符合条件的渠道' : '暂无渠道'}
                emptyDescription={
                  status || categoryId
                    ? '试试其他分类或状态'
                    : '配置数据渠道后，可在此查看调度并管理启停'
                }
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

      {editor && (
        <ConfigurationDialog
          editor={editor}
          selected={categoryId}
          categories={categories.data ?? []}
          onClose={() => setEditor(null)}
          onSaved={(createdId) => {
            if (editor.kind === 'category' && (editor.remove || createdId))
              updateParam('category', createdId ? String(createdId) : null)
            if (editor.kind === 'channel') {
              // 按主键升序的长列表中新增记录可能不在首页，直接定位到详情。
              if (createdId) navigate('/channels/' + createdId)
              else if (
                page > 1 &&
                !channels.isPlaceholderData &&
                channels.data?.total !== undefined &&
                channels.data.total <= (page - 1) * PAGE_SIZE
              )
                updateParam('page', String(page - 1))
            }
            setEditor(null)
          }}
        />
      )}
      {pauseTarget && (
        <PauseChannelDialog channel={pauseTarget} onClose={() => setPauseTarget(null)} />
      )}
    </div>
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
