import { useLayoutEffect, useRef, useState } from 'react'
import { Link, useLocation } from 'react-router-dom'
import { useListNavigation } from '../lib/useListParams'
import { filterFields, patchParams, positiveInt } from '../lib/listParams'
import { useArticlePage, useArticles } from '../features/operations/queries'
import { ArticleDrawer, ArticleState } from '../features/operations/ArticleDrawer'
import { PageHeader } from '../components/layout/PageHeader'
import { DataTable, TableTime, TableToolbar } from '../components/data/DataTable'
import { Pagination } from '../components/data/Pagination'
import { Button, RefreshButton } from '../components/ui/Button'
import { Card } from '../components/ui/Card'
import { Input } from '../components/ui/Input'
import { Select } from '../components/ui/Select'
import { ErrorState } from '../components/feedback/ErrorState'

/** 片段只能作为文本展示，关键词中的正则符号或标签均为普通字符。 */
function MatchContext({ text, term }: { text: string; term: string }) {
  const index = text.toLowerCase().indexOf(term.toLowerCase())
  return (
    <p className="mt-1 max-w-xl text-xs break-words whitespace-normal text-muted-foreground">
      {index < 0 || !term ? (
        text
      ) : (
        <>
          {text.slice(0, index)}
          <mark>{text.slice(index, index + term.length)}</mark>
          {text.slice(index + term.length)}
        </>
      )}
    </p>
  )
}

/** 可复制筛选地址，从详情返回时保留原来的页码。 */
export default function ArticlesPage() {
  const location = useLocation()
  // 只有抽屉主动跨页时沿用原位置。普通导航重建阅读状态，前进也不会复活旧选择。
  const reading = location.state?.reading ?? location.key
  return <ArticleResults key={reading} reading={reading} />
}

/** 同一轮连续阅读可替换地址中的页码，选中项和在途请求只属于本次挂载。 */
function ArticleResults({ reading }: { reading: string }) {
  const [params, setParams] = useListNavigation()
  const [selected, setSelected] = useState<number>()
  const filters = {
    q: params.get('q') ?? '',
    publishedFrom: params.get('publishedFrom') || undefined,
    publishedTo: params.get('publishedTo') || undefined,
    status: params.get('status') ?? '',
    // 渠道号只需转发，非法值交给服务端拒绝，不能清除条件后扩大查询范围。
    channelId: params.get('channelId') || undefined,
    page: positiveInt(params.get('page')) ?? 1,
  }
  const query = useArticles(filters)
  const getPage = useArticlePage()
  const [moving, setMoving] = useState(false)
  const [moveError, setMoveError] = useState<string>()
  // 关闭或浏览器回退之后，迟到的翻页请求不得重新打开抽屉或覆盖地址栏。
  const generation = useRef(0)
  useLayoutEffect(
    () => () => {
      // 离开再回来时地址可能完全相同，不能只比较 URL。保留其他订阅者仍在读取的请求。
      generation.current++
    },
    [],
  )
  const page = query.data
  const index = page?.items.findIndex((row) => row.id === selected) ?? -1
  /** 只在当前页没有相邻稿件时才请求另一页。
   * @param step 在结果顺序中前移或后移一条。
   * @returns 可执行的翻页操作，位于结果边界时为空。
   */
  function adjacent(step: -1 | 1) {
    if (!page || index < 0) return
    const local = page.items[index + step]
    const target = page.page + step
    if (!local && (target < 1 || (target - 1) * page.pageSize >= page.total)) return
    return async () => {
      const current = ++generation.current
      const location = window.location.href
      setMoveError(undefined)
      if (local) {
        setSelected(local.id)
        return
      }
      setMoving(true)
      try {
        const other = await getPage({ ...filters, page: target })
        if (current !== generation.current || location !== window.location.href) return
        const item = other.items.at(step === 1 ? 0 : -1)
        if (!item || item.id === selected || other.pageSize !== page.pageSize) {
          setMoveError('结果已变化，请刷新列表')
          return
        }
        setParams(patchParams(params, { page: target }), { replace: true, state: { reading } })
        setSelected(item.id)
      } catch {
        if (current === generation.current) setMoveError('翻页失败，请重试')
      } finally {
        if (current === generation.current) setMoving(false)
      }
    }
  }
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
            const values = filterFields(e.currentTarget, [
              'q',
              'channelId',
              'status',
              'publishedFrom',
              'publishedTo',
            ])
            setParams(patchParams(undefined, values))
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
          <Input
            type="date"
            name="publishedFrom"
            label="发布起日（东八区）"
            defaultValue={filters.publishedFrom}
          />
          <Input
            type="date"
            name="publishedTo"
            label="发布止日（东八区）"
            defaultValue={filters.publishedTo}
          />
          <Button type="submit">搜索</Button>
          <Button variant="outline" type="reset" onClick={() => setParams(new URLSearchParams())}>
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
                    <div>
                      <button
                        type="button"
                        className="panel-link text-left break-all"
                        onClick={() => setSelected(row.id)}
                      >
                        {row.title || '详情 #' + row.detailId + ' · ' + row.lastError}
                      </button>
                      {row.matchContext && (
                        <MatchContext term={filters.q.trim()} text={row.matchContext} />
                      )}
                    </div>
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
                  render: (row) => <ArticleState row={row} />,
                },
                {
                  key: 'published',
                  header: '发布时间',
                  render: (row) =>
                    row.publishedAt ? <TableTime value={row.publishedAt} absolute /> : '未知',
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
                onPageChange={(page) => setParams(patchParams(params, { page }))}
              />
            )}
          </>
        )}
      </Card>
      {selected && (
        <ArticleDrawer
          key={selected}
          id={selected}
          previous={adjacent(-1)}
          next={adjacent(1)}
          moving={moving}
          moveError={moveError}
          onClose={() => {
            generation.current++
            setMoving(false)
            setMoveError(undefined)
            setSelected(undefined)
          }}
        />
      )}
    </div>
  )
}
