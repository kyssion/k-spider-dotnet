import { useLayoutEffect, useRef, useState } from 'react'
import { Link, useLocation, type NavigateOptions } from 'react-router-dom'
import { useListNavigation } from '../lib/useListParams'
import { patchParams, positiveInt } from '../lib/listParams'
import { useArticlePage, useArticles } from '../features/operations/queries'
import { ArticleDrawer } from '../features/operations/ArticleDrawer'
import { PageHeader } from '../components/layout/PageHeader'
import { RefreshButton } from '../components/ui/Button'
import { Card } from '../components/ui/Card'
import { renderArticleFilters } from '../features/operations/articleFilters'
import { renderArticleTable } from '../features/operations/articleTable'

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
  // 每次换篇、关闭都清空跨页状态。等待和失败不同时出现。
  const [move, setMove] = useState<{ moving: true } | { moveError: string }>()
  // 关闭或浏览器回退之后，迟到的翻页请求不得重新打开抽屉或覆盖地址栏。
  const generation = useRef(0)
  useLayoutEffect(
    () => () => {
      // 离开再回来时地址可能完全相同，不能只比较 URL。保留其他订阅者仍在读取的请求。
      generation.current++
    },
    [],
  )
  // 列表按钮追加历史条目，连续阅读只替换当前页，两者均保留筛选。
  const goToPage = (page: number, options?: NavigateOptions) =>
    setParams(patchParams(params, { page }), options)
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
      if (local) return select(local.id)
      const url = location.href
      setMove({ moving: true })
      // 成功和失败都先核对当前阅读位置，晚到的错误同样不能清空新请求的等待状态。
      const other = await getPage({ ...filters, page: target }).catch(() => undefined)
      if (current !== generation.current) return
      if (url !== location.href) return setMove(undefined)
      if (!other) return setMove({ moveError: '翻页失败，请重试' })
      const item = other.items.at(step === 1 ? 0 : -1)
      if (!item || item.id === selected || other.pageSize !== page.pageSize) {
        return setMove({ moveError: '结果已变化，请刷新列表' })
      }
      goToPage(target, { replace: true, state: { reading } })
      select(item.id)
    }
  }
  /** 换篇与关闭都清空等待或失败状态，避免下篇沿用上篇的提示。
   * @param id 新文章编号，省略表示关闭。
   */
  function select(id?: number) {
    setMove(undefined)
    setSelected(id)
  }
  return (
    <div className="space-y-4 xl:space-y-5">
      <PageHeader
        title="文章"
        description="搜索标题或正文，核对原文与加工结果"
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
        {renderArticleFilters(params.toString(), filters, setParams)}
        {renderArticleTable(query, filters.q.trim(), select, goToPage)}
      </Card>
      {selected && (
        <ArticleDrawer
          key={selected}
          id={selected}
          previous={adjacent(-1)}
          next={adjacent(1)}
          {...move}
          onClose={() => {
            generation.current++
            select()
          }}
        />
      )}
    </div>
  )
}
