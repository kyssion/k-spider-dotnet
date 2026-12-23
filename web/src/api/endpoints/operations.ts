import { apiRequest, buildQuery } from '../client'
import type { PageResponse } from '../types'

/** 列表省略正文，失败记录使用原始详情编号定位。 */
export interface Article {
  id: number
  detailId: number
  sourceId: number
  channelId: number
  channelName: string
  title: string | null
  sourceUrl: string
  status: 'success' | 'failed'
  failCount: number
  lastError: string | null
  nextRetryAt: string | null
  updatedAt: string
  body?: string | null
}

/** 文章筛选条件在地址栏保留，分页不改变筛选。 */
export interface ArticleFilters {
  page: number
  q: string
  channelId?: number
  status: string
}

/** 重放任务按详情编号续做，完成的范围仍可能包含解析失败。 */
export interface ArticleJob {
  id: number
  kind: 'incremental' | 'replay'
  status: 'queued' | 'completed'
  fromId: number | null
  toId: number | null
  lastId: number
  succeeded: number
  failed: number
  updatedAt: string
}

/** 到期影响只读，相关详情和文章统计潜在级联范围。 */
export interface ChannelHealth {
  channelId: number
  name: string
  lastSourceAt: string | null
  retentionDays: number | null
  expiredSources: number
  affectedDetails: number
  affectedArticles: number
  stale: boolean
  repeatedFailure: boolean
}

/** 没有心跳时待办为空，页面不能将其解释为零。 */
export interface Operations {
  onlineNodes: number
  pending: number | null
  lastCycleAt: string | null
  failedArticles: number
  queuedJobs: number
  channels: ChannelHealth[]
  alerts: string[]
}

/**
 * 检索文章标题与正文。
 * @param filters 用户提交的筛选及页码。
 * @returns 不含正文的结果页。
 */
export function listArticles(filters: ArticleFilters) {
  return apiRequest<PageResponse<Article>>(
    '/api/articles' + buildQuery({ ...filters, pageSize: 20 }),
  )
}

/**
 * 按文章主键查看文本。
 * @param id 文章编号。
 * @returns 包含正文或解析失败原因的记录。
 */
export function getArticle(id: number) {
  return apiRequest<Article>('/api/articles/' + id)
}

/** 读取增量和重放的最近记录。
 * @returns 作业列表。
 */
export function listArticleJobs() {
  return apiRequest<ArticleJob[]>('/api/article-jobs')
}

/** 读取保留期影响和告警，不触发任何治理写操作。
 * @returns 监控与保留期快照。
 */
export function getOperations() {
  return apiRequest<Operations>('/api/operations')
}

/**
 * 登记重放请求，不等待独立工作进程执行。
 * @param range 经用户确认的详情编号闭区间。
 * @param range.fromId 起始详情编号。
 * @param range.toId 结束详情编号。
 * @returns 可用于追踪进度的作业编号。
 */
export function replayArticles(range: { fromId: number; toId: number }) {
  return apiRequest<{ id: number }>('/api/article-jobs', {
    method: 'POST',
    body: JSON.stringify(range),
  })
}
