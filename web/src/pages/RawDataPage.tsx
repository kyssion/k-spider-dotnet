import { useState, type FormEvent } from 'react'
import { Link, useNavigate, useParams } from 'react-router-dom'
import { useListParams } from '../lib/useListParams'
import type { SourceFilters } from '../api/endpoints/raw-data'
import { Pagination } from '../components/data/Pagination'
import { EmptyState } from '../components/feedback/EmptyState'
import { ErrorState, InvalidFilters } from '../components/feedback/ErrorState'
import { LoadingState } from '../components/feedback/LoadingState'
import { PageHeader } from '../components/layout/PageHeader'
import { Button, RefreshButton } from '../components/ui/Button'
import { Card } from '../components/ui/Card'
import { Input } from '../components/ui/Input'
import { Select } from '../components/ui/Select'
import { CategoryTree } from '../features/channels/CategoryTree'
import { useChannelCategories, useChannels } from '../features/channels/queries'
import { dataLabels, execLabels } from '../features/raw-data/labels'
import { Metadata, Reader } from '../features/raw-data/Reader'
import { useSources, useRefreshRaw } from '../features/raw-data/queries'
import { cn } from '../lib/cn'
import { filterId, patchParams, positiveInt } from '../lib/listParams'

/** 允许从渠道页直接进入，URL 只保存用户实际提交的筛选。 */
function readFilters(params: URLSearchParams): SourceFilters | undefined {
  const categoryId = filterId(params, 'categoryId')
  const channelId = filterId(params, 'channelId')
  const [detail, duplicate] = params.getAll('hasDetail')
  // 未指定时不限，只有明确的 false 才能过滤掉有详情的资源。
  if (
    categoryId === null ||
    channelId === null ||
    duplicate !== undefined ||
    (detail !== undefined && detail !== 'true' && detail !== 'false')
  )
    return
  const get = (name: string) => params.get(name) || undefined
  return {
    page: positiveInt(get('page')) ?? 1,
    pageSize: 20,
    categoryId,
    channelId,
    from: get('from'),
    to: get('to'),
    execStatus: get('execStatus'),
    dataStatus: get('dataStatus'),
    adapter: get('adapter'),
    recordKey: get('recordKey'),
    hasDetail: detail === undefined ? undefined : detail === 'true',
  }
}

type Apply = (patch: Record<string, string | number | undefined>) => void

/** 分类切换时清空旧渠道。独立的渠道翻页确保超过一百个渠道时仍可选取。 */
function Navigation({ filters, apply }: { filters: SourceFilters; apply: Apply }) {
  const [page, setPage] = useState(1)
  const categories = useChannelCategories()
  const channels = useChannels({ page, pageSize: 100, categoryId: filters.categoryId })
  const data = channels.data
  return (
    <Card className="min-w-0">
      <h2 className="panel-head border-b text-sm font-semibold">渠道分类</h2>
      {categories.isError ? (
        <ErrorState message={categories.error.message} onRetry={() => void categories.refetch()} />
      ) : !categories.data ? (
        <LoadingState />
      ) : (
        <CategoryTree
          categories={categories.data}
          selectedId={filters.categoryId ?? null}
          onSelect={(categoryId) =>
            apply({ categoryId: categoryId ?? undefined, channelId: undefined })
          }
        />
      )}
      <div className="border-t p-3">
        {channels.isError ? (
          <ErrorState message={channels.error.message} onRetry={() => void channels.refetch()} />
        ) : !data ? (
          <LoadingState />
        ) : (
          <Select
            label="指定渠道"
            value={filters.channelId ?? ''}
            disabled={channels.isPlaceholderData}
            onChange={(e) => apply({ channelId: e.target.value })}
          >
            <option value="">全部渠道</option>
            {filters.channelId && !data.items.some((c) => c.id === filters.channelId) && (
              <option value={filters.channelId}>渠道 #{filters.channelId}</option>
            )}
            {data.items.map((item) => (
              <option key={item.id} value={item.id}>
                {item.channelName}
              </option>
            ))}
          </Select>
        )}
      </div>
      {data && data.total > data.pageSize && <Pagination {...data} onPageChange={setPage} />}
    </Card>
  )
}

/** 筛选按 UTC 输入并在提交时校验闭开区间，不随浏览器时区漂移。 */
function FilterBar({ filters, apply }: { filters: SourceFilters; apply: Apply }) {
  const [error, setError] = useState('')
  const advanced = !!(filters.adapter || filters.recordKey || filters.from || filters.to)
  /** 仅在提交时请求，逐字输入不触发查询。 */
  function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    const data = new FormData(event.currentTarget)
    const field = (name: string) => String(data.get(name) ?? '')
    const time = (name: string) =>
      field(name) ? new Date(field(name) + 'Z').toISOString() : undefined
    const from = time('from'),
      to = time('to')
    if (from && to && from >= to) {
      setError('结束时间必须晚于开始时间')
      return
    }
    setError('')
    apply({
      execStatus: field('execStatus'),
      dataStatus: field('dataStatus'),
      hasDetail: field('hasDetail'),
      adapter: field('adapter'),
      recordKey: field('recordKey'),
      from,
      to,
    })
  }
  return (
    <Card className="p-4">
      <form className="space-y-3" onSubmit={submit}>
        <div className="flex flex-wrap items-end gap-3">
          <Select label="执行状态" name="execStatus" defaultValue={filters.execStatus}>
            <option value="">全部状态</option>
            {Object.entries(execLabels).map(([k, v]) => (
              <option key={k} value={k}>
                {v}
              </option>
            ))}
          </Select>
          <Select label="数据状态" name="dataStatus" defaultValue={filters.dataStatus}>
            <option value="">全部状态</option>
            {Object.entries(dataLabels).map(([k, v]) => (
              <option key={k} value={k}>
                {v}
              </option>
            ))}
          </Select>
          <Select label="关联详情" name="hasDetail" defaultValue={filters.hasDetail?.toString()}>
            <option value="">不限</option>
            <option value="true">有详情</option>
            <option value="false">无详情</option>
          </Select>
          <Button type="submit">筛选</Button>
          <Link
            to="/raw-data"
            className="panel-link h-9"
            onClick={(e) => {
              e.currentTarget.closest('form')?.reset()
              setError('')
            }}
          >
            重置
          </Link>
        </div>
        <details open={advanced}>
          <summary className="cursor-pointer text-sm text-muted-foreground">
            时间范围、适配器与资源键
          </summary>
          <div className="mt-2 grid gap-3 sm:grid-cols-2 xl:grid-cols-4">
            <Input
              label="开始时间（UTC）"
              name="from"
              type="datetime-local"
              defaultValue={filters.from?.slice(0, 16)}
            />
            <Input
              label="结束时间（UTC，不含）"
              name="to"
              type="datetime-local"
              defaultValue={filters.to?.slice(0, 16)}
            />
            <Input label="列表适配器" name="adapter" defaultValue={filters.adapter} />
            <Input label="资源键（精确匹配）" name="recordKey" defaultValue={filters.recordKey} />
          </div>
        </details>
        {error && (
          <p role="alert" className="text-sm text-destructive">
            {error}
          </p>
        )}
      </form>
    </Card>
  )
}

/** 宽屏三栏联动，窄屏阅读时保留能返回原筛选与页码的链接。 */
export default function RawDataPage() {
  const params = useListParams()
  const filters = readFilters(params)
  return filters ? <Browser filters={filters} params={params} /> : <InvalidFilters to="/raw-data" />
}

/** 分类导航、列表和阅读器必须使用同一个已校验的地址。 */
function Browser({ filters, params }: { filters: SourceFilters; params: URLSearchParams }) {
  const { id } = useParams()
  const sourceId = positiveInt(id)
  const navigate = useNavigate()
  const sources = useSources(filters)
  const { busy, refresh } = useRefreshRaw()
  const data = sources.data
  const search = params.size ? '?' + params.toString() : ''
  /** 切换范围时同时关闭旧资源并重置页码。 */
  function apply(patch: Parameters<Apply>[0]) {
    navigate('/raw-data?' + patchParams(params, patch, ['page']))
  }
  return (
    <div className="space-y-4">
      <PageHeader
        title="数据浏览"
        description="按渠道查找资源，阅读采集到的原始内容"
        actions={<RefreshButton busy={busy} onClick={() => void refresh()} />}
      />
      <div className={id ? 'hidden xl:block' : undefined}>
        <FilterBar key={search} filters={filters} apply={apply} />
      </div>
      <div
        className={cn(
          'grid items-start gap-4 xl:grid-cols-[208px_1fr_1.5fr]',
          !id && 'lg:grid-cols-[208px_minmax(0,1fr)]',
        )}
      >
        <div className={id ? 'hidden min-w-0 xl:block' : 'min-w-0'}>
          <Navigation key={filters.categoryId} filters={filters} apply={apply} />
        </div>
        <Card className={cn('min-w-0', id && 'hidden xl:block')}>
          <div className="panel-head border-b">
            <h2 className="panel-title">资源列表</h2>
            <span className="text-sm text-muted-foreground">
              {data && '共 ' + data.total + ' 条'}
            </span>
          </div>
          {sources.isError ? (
            <ErrorState message={sources.error.message} onRetry={() => void sources.refetch()} />
          ) : !data ? (
            <LoadingState />
          ) : (
            <>
              {!data.items.length ? (
                <EmptyState title="暂无资源" description="试试其他渠道或筛选条件" />
              ) : (
                <div className="max-h-[70vh] overflow-auto">
                  {data.items.map((item) => (
                    <Link
                      key={item.id}
                      to={'/raw-data/sources/' + item.id + search}
                      aria-current={item.id === sourceId ? 'page' : undefined}
                      className={cn(
                        'block space-y-1.5 border-b p-4 text-sm hover:bg-muted',
                        item.id === sourceId && 'bg-secondary',
                      )}
                    >
                      <span className="flex items-center justify-between gap-2">
                        <span className="truncate font-medium">{item.channelName}</span>
                        <span className="shrink-0 text-xs text-primary">
                          {item.detailCount} 条详情
                        </span>
                      </span>
                      <span className="block truncate font-mono text-xs" title={item.recordKey}>
                        {item.recordKey}
                      </span>
                      <Metadata item={item} />
                    </Link>
                  ))}
                </div>
              )}
              <Pagination {...data} onPageChange={(page) => apply({ page })} />
            </>
          )}
        </Card>
        {sourceId ? (
          <Reader key={sourceId} sourceId={sourceId} back={'/raw-data' + search} />
        ) : id ? (
          <Card>
            <EmptyState
              title="无效的资源编号"
              action={<Link to={'/raw-data' + search}>返回列表</Link>}
            />
          </Card>
        ) : (
          <Card className="hidden xl:block">
            <EmptyState title="选择一条资源" description="在这里查看资源原文与关联详情" />
          </Card>
        )}
      </div>
    </div>
  )
}
