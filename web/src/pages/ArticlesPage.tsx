import { useState } from 'react'
import { Link, useSearchParams } from 'react-router-dom'
import { useArticles } from '../features/operations/queries'
import { ArticleDrawer } from '../features/operations/ArticleDrawer'
import { PageHeader } from '../components/layout/PageHeader'
import { DataTable, TableTime, TableToolbar } from '../components/data/DataTable'
import { Pagination } from '../components/data/Pagination'
import { Button, RefreshButton } from '../components/ui/Button'
import { Badge } from '../components/ui/Badge'
import { Card } from '../components/ui/Card'
import { Input } from '../components/ui/Input'
import { Select } from '../components/ui/Select'
import { ErrorState } from '../components/feedback/ErrorState'

/** 可复制筛选地址，从详情返回时保留原来的页码。 */
export default function ArticlesPage() {
  const [params, setParams] = useSearchParams()
  const [selected, setSelected] = useState<number>()
  const filters = {
    q: params.get('q') ?? '',
    status: params.get('status') ?? '',
    channelId: Number(params.get('channelId')) || undefined,
    page: Number(params.get('page')) || 1,
  }
  const query = useArticles(filters)
  return (
    <div className="space-y-4 xl:space-y-5">
      <PageHeader
        title="文章"
        description="按标题或正文搜索，核对采集原文与解析结果"
        actions={
          <>
            <Link className="panel-link" to="/operations">
              重放管理
            </Link>
            <RefreshButton busy={query.isFetching} onClick={() => void query.refetch()} />
          </>
        }
      />
      <Card>
        <form
          key={params.toString()}
          className="flex flex-wrap items-end gap-3 border-b p-4"
          onSubmit={(e) => {
            e.preventDefault()
            const fields = new FormData(e.currentTarget)
            const next = new URLSearchParams()
            for (const key of ['q', 'channelId', 'status']) {
              const value = String(fields.get(key) ?? '').trim()
              if (value) next.set(key, value)
            }
            setParams(next)
          }}
        >
          {/* 筛选项装不下时换行，不能把搜索框挤到只剩内边距。 */}
          <div className="min-w-48 flex-1">
            <Input
              name="q"
              label="关键词"
              maxLength={200}
              placeholder="搜索标题、正文"
              defaultValue={filters.q}
            />
          </div>
          <Input
            name="channelId"
            type="number"
            label="渠道编号"
            placeholder="全部渠道"
            min={1}
            defaultValue={filters.channelId}
          />
          <Select label="加工状态" name="status" defaultValue={filters.status}>
            <option value="">全部状态</option>
            <option value="success">成功</option>
            <option value="failed">失败</option>
          </Select>
          <Button type="submit">搜索</Button>
          <Button variant="outline" type="reset" onClick={() => setParams({})}>
            重置
          </Button>
        </form>
        <TableToolbar label="加工结果" icon="panel" total={query.data?.total} />
        {query.isError ? (
          <ErrorState message={query.error.message} onRetry={() => void query.refetch()} />
        ) : (
          <>
            <DataTable
              rows={query.data?.items ?? []}
              loading={query.isPending}
              rowKey={(row) => row.id}
              ariaLabel="文章结果"
              emptyTitle="没有匹配的文章"
              columns={[
                {
                  key: 'title',
                  header: '标题',
                  slot: 'title',
                  render: (row) => (
                    <button
                      type="button"
                      className="panel-link text-left break-all"
                      onClick={() => setSelected(row.id)}
                    >
                      {row.title || '详情 #' + row.detailId + ' · ' + row.lastError}
                    </button>
                  ),
                },
                {
                  key: 'channel',
                  header: '渠道',
                  render: (row) => (
                    <Link className="panel-link" to={'/articles?channelId=' + row.channelId}>
                      {row.channelName} #{row.channelId}
                    </Link>
                  ),
                },
                { key: 'detail', header: '详情编号', render: (row) => '#' + row.detailId },
                {
                  key: 'status',
                  header: '加工状态',
                  slot: 'status',
                  render: (row) =>
                    row.status === 'success' ? (
                      <Badge tone="success">成功</Badge>
                    ) : (
                      <Badge tone="danger">失败 {row.failCount} 次</Badge>
                    ),
                },
                {
                  key: 'updated',
                  header: '最近加工',
                  slot: 'time',
                  render: (row) => <TableTime value={row.updatedAt} />,
                },
              ]}
            />
            {query.data && (
              <Pagination
                {...query.data}
                onPageChange={(page) => {
                  const next = new URLSearchParams(params)
                  next.set('page', String(page))
                  setParams(next)
                }}
              />
            )}
          </>
        )}
      </Card>
      {selected && (
        <ArticleDrawer key={selected} id={selected} onClose={() => setSelected(undefined)} />
      )}
    </div>
  )
}
