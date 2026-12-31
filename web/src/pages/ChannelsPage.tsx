import { Link, useNavigate } from 'react-router-dom'
import { useListNavigation, useScopedSelection } from '../lib/useListParams'
import { PageHeader } from '../components/layout/PageHeader'
import { Card } from '../components/ui/Card'
import { Button, RefreshButton } from '../components/ui/Button'
import { Icon } from '../components/ui/Icon'
import { TableToolbar } from '../components/data/DataTable'
import { Pagination } from '../components/data/Pagination'
import { ErrorState, InvalidFilters } from '../components/feedback/ErrorState'
import { LoadingState } from '../components/feedback/LoadingState'
import { ConfigurationDialog } from '../features/channels/ConfigurationDialog'
import type { Editor } from '../features/channels/configuration'
import { CategoryPanel } from '../features/channels/CategoryPanel'
import { ChannelTable } from '../features/channels/ChannelTable'
import { useChannelCategories, useChannels } from '../features/channels/queries'
import { getChannelStatus } from '../lib/status'
import { filterId, listParams, positiveInt } from '../lib/listParams'

/** 服务端分页固定页大小；admin 对 pageSize 有上限保护。 */
const PAGE_SIZE = 20

/**
 * 渠道列表页。
 *
 * 分类树 + 状态筛选与页码放在 URL，刷新/回退可恢复；暂停需二次确认，
 * 恢复直接执行；成功后失效渠道查询。
 */
export function ChannelsPage() {
  const list = useListNavigation()
  const [params] = list
  const categoryId = filterId(params, 'category')
  // 先隔离无效地址，避免停用查询后仍展示缓存中的未筛选行和操作。
  return categoryId === null ? (
    <InvalidFilters to="/channels" />
  ) : (
    <ChannelList list={list} categoryId={categoryId} />
  )
}

/** 查询允许长整数，只有可精确定位的分类才能预填到写入表单。 */
function ChannelList({
  list,
  categoryId,
}: {
  list: ReturnType<typeof useListNavigation>
  categoryId?: number | string
}) {
  const navigate = useNavigate()
  const [searchParams, setSearchParams] = list
  const page = positiveInt(searchParams.get('page')) ?? 1
  const status = searchParams.get('status') ?? undefined
  const channels = useChannels({ page, pageSize: PAGE_SIZE, status, categoryId })
  const categories = useChannelCategories()
  // 编辑目标绑定打开时的查询范围。换页或回退时立即清除，同范围刷新失败也保留表单与微秒版本。
  const scope = searchParams.toString()
  const [editor, edit] = useScopedSelection<Editor>(scope)
  const updateParam = (key: string, value: string | null) =>
    setSearchParams(listParams(searchParams, key, value))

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
              onClick={() => edit({ kind: 'category' })}
            >
              新建分类
            </Button>
            <Button disabled={!categories.data} onClick={() => edit({ kind: 'channel' })}>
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
        <CategoryPanel
          categories={categories}
          categoryId={categoryId ?? null}
          onSelect={(id) => updateParam('category', id === null ? null : String(id))}
          onEdit={edit}
        />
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
          {channels.isLoading ? (
            <LoadingState />
          ) : channels.isError ? (
            <ErrorState message={channels.error.message} onRetry={() => void channels.refetch()} />
          ) : (
            <>
              {/* 回退或切换范围时同时卸载暂停确认和上一页的恢复错误。 */}
              <ChannelTable
                key={scope}
                rows={channels.data?.items ?? []}
                filtered={!!(status || categoryId)}
                placeholder={channels.isPlaceholderData}
                onEdit={edit}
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
          selected={typeof categoryId === 'number' ? categoryId : null}
          categories={categories.data ?? []}
          onClose={() => edit()}
          onSaved={(createdId) => {
            if (editor.kind === 'category' && (editor.remove || createdId))
              updateParam('category', createdId ? String(createdId) : null)
            if (editor.kind === 'channel') {
              // 新增直接定位到详情。移出筛选或删除末行后，按刷新后的实际总数回到上一页。
              if (createdId) navigate('/channels/' + createdId)
              else if (
                page > 1 &&
                !channels.isPlaceholderData &&
                channels.data &&
                channels.data.total <= (page - 1) * PAGE_SIZE
              )
                updateParam('page', String(page - 1))
            }
            edit()
          }}
        />
      )}
    </div>
  )
}
