import { Link } from 'react-router-dom'
import { useListNavigation } from '../lib/useListParams'
import type { AdapterCatalog, AdapterItem } from '../api/endpoints/channels'
import { PageHeader } from '../components/layout/PageHeader'
import { DataTable, TableTime, type DataTableColumn } from '../components/data/DataTable'
import { Pagination } from '../components/data/Pagination'
import { LoadingState } from '../components/feedback/LoadingState'
import { ErrorState } from '../components/feedback/ErrorState'
import { EmptyState } from '../components/feedback/EmptyState'
import { Badge } from '../components/ui/Badge'
import { Card } from '../components/ui/Card'
import { Dialog } from '../components/ui/Dialog'
import { Button, RefreshButton } from '../components/ui/Button'
import { Input } from '../components/ui/Input'
import { Icon } from '../components/ui/Icon'
import { useAdapterCatalog } from '../features/channels/queries'
import { patchParams, positiveInt } from '../lib/listParams'

const PAGE_SIZE = 20

/** 明确支持优先，只有所有在线节点都上报时才能判断无支持节点。 */
function Support({ catalog, item }: { catalog: AdapterCatalog; item: AdapterItem }) {
  const count = item.supportingNodeIds.length
  if (count) return <Badge tone="success">{count} 个节点支持</Badge>
  if (!catalog.onlineCount) return <Badge>无在线节点</Badge>
  if (catalog.reportedCount < catalog.onlineCount) return <Badge tone="warning">能力未确认</Badge>
  return <Badge tone="danger">暂无节点支持</Badge>
}

/** 抽屉按编码定位，刷新时使用同一响应中的节点与渠道，避免展示失效的旧对象。 */
function AdapterDetails({
  item,
  catalog,
  onClose,
}: {
  item: AdapterItem
  catalog: AdapterCatalog
  onClose: () => void
}) {
  return (
    <Dialog open placement="right" title={item.name} onClose={onClose}>
      <div className="space-y-5 break-all">
        <div className="space-y-1.5">
          <p className="font-mono text-primary">{item.code}</p>
          <p>
            解析器 · <span className="font-mono">{item.parserCode}</span>
          </p>
          <p className="text-xs text-muted-foreground">
            目录更新 <TableTime absolute value={item.updateTime} />
          </p>
        </div>
        <section className="space-y-2 border-t pt-4">
          <h3 className="panel-title">
            <Icon name="code" />
            用途与配置参数
          </h3>
          <p className="whitespace-pre-wrap">{item.description || '该适配器未提供说明'}</p>
        </section>
        <section className="space-y-2 border-t pt-4">
          <h3 className="panel-title">
            <Icon name="server" />
            在线支持情况
          </h3>
          <Support catalog={catalog} item={item} />
          {catalog.onlineCount > catalog.reportedCount && (
            <p className="text-xs text-muted-foreground">
              另有 {catalog.onlineCount - catalog.reportedCount} 个在线节点未上报能力。
            </p>
          )}
          {item.supportingNodeIds.map((id) => (
            <p className="font-mono text-xs" key={id}>
              {id}
            </p>
          ))}
          <p className="text-xs text-muted-foreground">
            新任务只派给同时支持列表、详情、执行版本和目标域名的在线节点。
          </p>
        </section>
        <section className="space-y-2 border-t pt-4">
          <h3 className="panel-title">
            <Icon name="layers" />
            关联渠道 · {item.channels.length}
          </h3>
          {!item.channels.length && <p className="text-muted-foreground">暂无关联渠道</p>}
          {item.channels.map((c) => (
            <Link
              key={c.id}
              className="flex items-center justify-between gap-3 rounded-md bg-muted p-3 hover:text-primary"
              to={'/channels/' + c.id}
            >
              <span>
                {c.channelName} <span className="text-xs text-muted-foreground">#{c.id}</span>
              </span>
              <span className="shrink-0 text-xs">
                {c.asSource && c.asDetail ? '列表与详情' : c.asSource ? '列表' : '详情'} →
              </span>
            </Link>
          ))}
        </section>
      </div>
    </Dialog>
  )
}

/** 同一份目录在本地搜索和分页，URL 支持从渠道详情直接打开编码。 */
export function AdapterCatalogPage() {
  const query = useAdapterCatalog()
  const catalog = query.data
  const [params, setParams] = useListNavigation()
  const search = params.get('q') ?? ''
  const role = params.get('type')
  const code = params.get('code')
  const selected = catalog?.items.find((item) => item.code === code)
  const word = search.trim().toLowerCase()
  const matches =
    catalog?.items.filter(
      (item) =>
        (!role || role === item.type) &&
        [item.name, item.code, item.parserCode].some((value) => value.toLowerCase().includes(word)),
    ) ?? []
  const page = Math.min(
    positiveInt(params.get('page')) ?? 1,
    Math.max(1, Math.ceil(matches.length / PAGE_SIZE)),
  )

  /** 修改筛选重置页码，输入查询时不让浏览器历史逐字增长。 */
  function update(key: string, value?: string) {
    const next = patchParams(
      params,
      { [key]: value },
      key === 'type' || key === 'q' ? ['page'] : [],
    )
    setParams(next, { replace: key === 'q' || key === 'code' })
  }
  const columns: DataTableColumn<AdapterItem>[] = [
    {
      key: 'name',
      header: '适配器',
      slot: 'title',
      render: (item) => (
        <button
          type="button"
          className="table-name block text-left hover:text-primary sm:max-w-44 sm:truncate"
          onClick={() => update('code', item.code)}
        >
          {item.name}
          <span className="table-meta font-mono" title={item.code}>
            {item.code}
          </span>
        </button>
      ),
    },
    {
      key: 'type',
      header: '类型',
      slot: 'status',
      render: (item) => (
        <Badge tone={item.type === 'source' ? 'info' : 'neutral'}>
          {item.type === 'source' ? '列表' : '详情'}
        </Badge>
      ),
    },
    {
      key: 'parser',
      header: '解析器',
      render: (item) => (
        <span className="block font-mono text-xs sm:max-w-44 sm:truncate" title={item.parserCode}>
          {item.parserCode}
        </span>
      ),
    },
    {
      key: 'channels',
      header: '关联渠道',
      render: (item) => <span>{item.channels.length} 个</span>,
    },
    {
      key: 'nodes',
      header: '节点支持',
      render: (item) => catalog && <Support catalog={catalog} item={item} />,
    },
    {
      key: 'updated',
      header: '目录更新',
      slot: 'time',
      render: (item) => <TableTime value={item.updateTime} />,
    },
    {
      key: 'open',
      header: '操作',
      slot: 'actions',
      render: (item) => (
        <Button variant="outline" size="sm" onClick={() => update('code', item.code)}>
          查看详情
        </Button>
      ),
    },
  ]
  return (
    <div className="space-y-4">
      <PageHeader
        title="适配器目录"
        description="查看抓取实现、对应解析器与在线节点的支持情况"
        actions={
          <>
            <Link className="panel-link" to="/channels">
              渠道管理 <Icon name="arrow-right" />
            </Link>
            <RefreshButton busy={query.isFetching} onClick={() => void query.refetch()} />
          </>
        }
      />
      {query.isError ? (
        <ErrorState message={query.error.message} onRetry={() => void query.refetch()} />
      ) : !catalog ? (
        <LoadingState label="正在读取适配器目录…" />
      ) : (
        <Card className="overflow-hidden">
          <div className="panel-head border-b">
            <h2 className="panel-title">
              <Icon name="code" />
              已登记 {catalog.items.length} 个适配器
            </h2>
            <span className="flex flex-wrap items-center gap-2 text-[13px] text-muted-foreground">
              <Icon name="server" />
              在线抓取节点 {catalog.onlineCount} · 已上报能力 {catalog.reportedCount}
            </span>
          </div>
          {!catalog.items.length ? (
            <EmptyState
              title="尚未登记适配器"
              description="部署包含适配器与解析器的 crawler，启动时会自动同步。也可执行 --list-adapters 检查当前版本。"
            />
          ) : (
            <>
              <div className="panel-head">
                <div className="flex gap-1">
                  {[
                    ['', '全部'],
                    ['source', '列表'],
                    ['detail', '详情'],
                  ].map(([value, label]) => (
                    <Button
                      key={value}
                      size="sm"
                      aria-pressed={value === (role ?? '')}
                      variant={value === (role ?? '') ? 'secondary' : 'ghost'}
                      onClick={() => update('type', value)}
                    >
                      {label}
                    </Button>
                  ))}
                </div>
                <Input
                  type="search"
                  aria-label="搜索适配器"
                  placeholder="名称、编码或解析器"
                  value={search}
                  onChange={(e) => update('q', e.target.value)}
                />
              </div>
              <DataTable
                columns={columns}
                rows={matches.slice((page - 1) * PAGE_SIZE, page * PAGE_SIZE)}
                rowKey={(item) => item.code}
                ariaLabel="适配器列表"
                emptyTitle="没有匹配的适配器"
                emptyDescription="试试其他类型或搜索词"
              />
              <Pagination
                page={page}
                pageSize={PAGE_SIZE}
                total={matches.length}
                onPageChange={(n) => update('page', String(n))}
              />
            </>
          )}
          {code && !selected && (
            <p className="panel-head border-t text-sm text-muted-foreground">
              目录中未找到编码 {code}
              <Button size="sm" variant="outline" onClick={() => update('code')}>
                关闭
              </Button>
            </p>
          )}
          {selected && (
            <AdapterDetails item={selected} catalog={catalog} onClose={() => update('code')} />
          )}
        </Card>
      )}
    </div>
  )
}
