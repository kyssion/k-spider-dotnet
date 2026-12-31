import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import {
  getArticle,
  listArticleFaults,
  listDetailFaults,
  resumeDetailFault,
  type ArticleFault,
  type DetailFault,
  resumeArticleFault,
  listArticles,
  getArticleQuality,
  getTrends,
  listArticleJobs,
  replayArticles,
  resumeArticleJob,
  resumeHost,
  type JobFilters,
  type ArticleFilters,
} from '../../api/endpoints/operations'
import { getOperations } from '../../api/endpoints/monitoring'
import { invalidateQueries, queryKeys } from '../../lib/query-keys'

/** 地址栏驱动，避免跨渠道展示前次搜索结果。 */
export function useArticles(filters: ArticleFilters) {
  return useQuery({
    queryKey: queryKeys.articles.list(filters),
    queryFn: ({ signal }) => listArticles(filters, signal),
  })
}

/** 跨页阅读复用列表缓存和请求取消机制，页边界按返回的实际记录定位。 */
export function useArticlePage() {
  const client = useQueryClient()
  return (filters: ArticleFilters) =>
    client.fetchQuery({
      retry: false,
      queryKey: queryKeys.articles.list(filters),
      queryFn: ({ signal }) => listArticles(filters, signal),
    })
}

/** 仅在打开文章抽屉后读取正文。 */
export function useArticle(id: number) {
  return useQuery({ queryKey: queryKeys.articles.detail(id), queryFn: () => getArticle(id) })
}

/** 状态页面可见时更新监控快照。 */
export function useOperations() {
  return useQuery({
    queryKey: queryKeys.operations,
    queryFn: getOperations,
    refetchInterval: 30000,
  })
}

/** 仅展开与手动刷新时查询。切换窗口、重连或定时巡检都不重复扫描存量。 */
export function useArticleQuality() {
  return useQuery({
    queryKey: queryKeys.articleQuality,
    queryFn: ({ signal }) => getArticleQuality(signal),
    gcTime: 0,
    retry: false,
    refetchOnWindowFocus: false,
    refetchOnReconnect: false,
  })
}

/** 展开历史后才轮询，切换指标共用同一份返回值。 */
export function useTrends(period: '24h' | '7d') {
  return useQuery({
    queryKey: queryKeys.trends(period),
    queryFn: () => getTrends(period),
    refetchInterval: 300000,
  })
}

/** 作业执行时间不确定，展示最新已提交批次。 */
export function useArticleJobs(filters: JobFilters) {
  return useQuery({
    queryKey: queryKeys.articles.history(filters),
    queryFn: () => listArticleJobs(filters),
    refetchInterval: 10000,
  })
}

/** 新建范围重放仅在成功后刷新，回执丢失时保留原幂等键供人工重试。 */
export function useReplay() {
  const client = useQueryClient()
  return useMutation({
    mutationFn: replayArticles,
    retry: false,
    onSuccess: () => invalidateQueries(client, queryKeys.articles.jobs, queryKeys.operations),
  })
}

/** 主机必须使用本次核对编号，不可与重放作业编号互换。 */
export type ResumeTarget = { id: number; nextId: number } | { host: string; id: string }

/** 作业用数值编号，主机核对用独立 UUID。冲突或回执丢失时重新读取状态，不重发写请求。 */
export function useResumeOperation() {
  const client = useQueryClient()
  return useMutation({
    // 接口的编号类型可能异常，恢复入口必须由确认框对应的业务对象决定。
    mutationFn: (target: ResumeTarget) =>
      'host' in target ? resumeHost(target.id) : resumeArticleJob(target.id),
    retry: false,
    onSettled: (_, __, target) =>
      'host' in target
        ? client.invalidateQueries({ queryKey: queryKeys.operations })
        : invalidateQueries(client, queryKeys.operations, queryKeys.articles.jobs),
  })
}

/** 用运行保障公共前缀失效缓存，恢复后同步刷新计数和列表。
 * @param kind 隔离阶段，同编号在不同阶段不通用。
 * @param after 上页最后的故障编号。
 * @returns 当前输入故障查询。
 */
export function useFaults(kind: 'article' | 'detail', after: number) {
  return useQuery<(ArticleFault | DetailFault)[]>({
    queryKey: queryKeys.faults(kind, after),
    queryFn: () => (kind === 'detail' ? listDetailFaults(after) : listArticleFaults(after)),
    refetchInterval: 30000,
  })
}

/** 写请求失败时须由操作员复核输入版本再重试。
 * @param kind 只恢复所选阶段的故障。
 * @returns 不自动重发的恢复操作。
 */
export function useResumeFault(kind: 'article' | 'detail') {
  const client = useQueryClient()
  return useMutation({
    mutationFn: kind === 'detail' ? resumeDetailFault : resumeArticleFault,
    retry: false,
    // 等待活动列表重读，历史游标缓存一同失效，切走页面也不能漏掉这次核对。
    onSettled: () => invalidateQueries(client, queryKeys.articles.jobs, queryKeys.operations),
  })
}
