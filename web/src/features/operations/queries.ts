import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import {
  getArticle,
  listArticleFaults,
  resumeArticleFault,
  listArticles,
  getOperations,
  listArticleJobs,
  replayArticles,
  resumeArticleJob,
  type JobFilters,
  type ArticleFilters,
} from '../../api/endpoints/operations'
import { queryKeys } from '../../lib/query-keys'

/** 地址栏驱动，避免跨渠道展示前次搜索结果。 */
export function useArticles(filters: ArticleFilters) {
  return useQuery({
    queryKey: queryKeys.articles.list(filters),
    queryFn: () => listArticles(filters),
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

/** 作业执行时间不确定，展示最新已提交批次。 */
export function useArticleJobs(filters: JobFilters) {
  return useQuery({
    queryKey: queryKeys.articles.history(filters),
    queryFn: () => listArticleJobs(filters),
    refetchInterval: 10000,
  })
}

/** 禁止自动重发写请求，提交成功后只刷新作业与监控。 */
function useJobMutation<T, R>(mutationFn: (input: T) => Promise<R>) {
  const client = useQueryClient()
  return useMutation({
    mutationFn,
    retry: false,
    onSuccess: () =>
      Promise.all([
        client.invalidateQueries({ queryKey: queryKeys.articles.jobs }),
        client.invalidateQueries({ queryKey: queryKeys.operations }),
      ]),
  })
}

/** 新建范围重放，保留返回的作业编号。 */
export function useReplay() {
  return useJobMutation(replayArticles)
}

/** 恢复原作业，冲突时提示重新核对。 */
export function useResumeJob() {
  return useJobMutation(resumeArticleJob)
}

/** 用运行保障公共前缀失效缓存，恢复后同步刷新计数和列表。
 * @param after 上页最后的故障编号。
 * @returns 当前输入故障查询。
 */
export function useArticleFaults(after: number) {
  return useQuery({
    queryKey: queryKeys.articleFaults(after),
    queryFn: () => listArticleFaults(after),
    refetchInterval: 30000,
  })
}

/** 写请求失败时须由操作员复核输入版本再重试。 */
export function useResumeFault() {
  return useJobMutation(resumeArticleFault)
}
