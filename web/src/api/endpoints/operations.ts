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
  inputState: 'current' | 'pending' | 'unsupported'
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
  status: 'queued' | 'paused' | 'completed'
  createdAt: string
  skipped: number | null
  storageFailures: number
  /** 只有游标前进时更新。旧服务或尚未推进时没有时间。 */
  lastProgressAt?: string | null
  storageDetailId: number | null
  lastError: string | null
  nextAttemptAt: string | null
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
  lastAttemptAt: string | null
  lastSuccessAt: string | null
  lastSuccessfulRoundAt: string | null
  lastAddedAt: string | null
  inactiveTaskId: number | null
  abandonedTaskId: number | null
  retentionDays: number | null
  expiredSources: number
  affectedDetails: number
  affectedArticles: number
  stale: boolean
  repeatedFailure: boolean
  pendingDetails: number
  blockedDetails: number
  noNewData: boolean
  /** 旧服务没有本次建单与分类统计，不能沿用上一轮报告的状态。 */
  latestTaskId?: number | null
  latestTaskStatus?: string | null
  latestTaskAt?: string | null
  latestTaskError?: string | null
  retryingDetails?: number
  isolatedDetails?: number
  /** 异常时间须人工核对，不能并入正常内容退避。 */
  invalidRetryDetails?: number
  invalidRetrySourceId?: number | null
  /** 旧响应没有失败计数诊断，样例编号只用于核对原始记录。 */
  invalidFailureCountDetails?: number
  invalidFailureCountSourceId?: number | null
  reportTaskId: number | null
  /** 页码只反映最新派发，旧任务或未启用逐页提交时为空。 */
  completedPages: number | null
  failedPage: number | null
  listComplete: boolean | null
  /** 旧报告没有停止原因。提交结果未知时不能推断失败页。 */
  listStopReason?:
    'completed' | 'scan_limit' | 'read_error' | 'parse_error' | 'write_error' | 'unknown' | null
  discovered: number
  uniqueLinks: number
  listed: number
  /** 被列表保存预算截断的已知新键，扫描范围外的数量未知。 */
  unlisted: number
  scanCapped: boolean
  discoveryLimitStreak: number
  oldestPendingAt: string | null
  added: number
  updated: number
}

/** 主机保护独立于渠道。只有允许人工复核时才提供恢复编号。 */
export interface HostWait {
  host: string
  cooldownUntil: string | null
  leaseUntil: string | null
  reason: string | null
  reviewId: string | null
}

/** 核对后只解除对应的过期占用，禁止用主机名代替编号。
 * @param id 运行保障返回的本次恢复编号。
 * @returns 操作完成信号。
 */
export function resumeHost(id: string) {
  return apiRequest<void>('/api/host-reviews/' + encodeURIComponent(id) + '/resume', {
    method: 'POST',
  })
}

/** 没有心跳时待办为空，页面不能将其解释为零。 */
export interface Operations {
  onlineNodes: number
  /** 上一完整周期的快照。旧版心跳不提供分项，不能按零展示。 */
  incremental?: {
    freshPending: number
    upgradePending: number
    retryPending: number
    oldestReadyAt: string | null
    upgradeSince: string | null
    lastSuccessAt: string | null
  } | null
  pending: number | null
  lastCycleAt: string | null
  failedArticles: number
  queuedJobs: number
  pausedJobs: number
  retryingJobs: number
  oldestQueuedAt: string | null
  /** 仅追踪到期的排队作业，未开始时最近推进时间为空。 */
  oldestReadyReplay?: {
    id: number
    lastId: number
    lastProgressAt: string | null
    readySince: string
  } | null
  waitingArticles: number
  unsupportedDetails: number
  incrementalFaults: number
  detailFaults: number
  hostWaits?: HostWait[]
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

/** 作业过滤字段和页码同步写入地址栏，支持刷新后继续追踪。 */
export interface JobFilters {
  id: string
  kind: string
  status: string
  page: number
}

/** 服务端先筛选再分页，避免增量记录挤出重放。
 * @param filters 当前作业筛选条件。
 * @returns 保留范围内的作业页。
 */
export function listArticleJobs(filters: JobFilters) {
  return apiRequest<PageResponse<ArticleJob>>(
    '/api/article-jobs/history' + buildQuery({ ...filters, pageSize: 10 }),
  )
}

/** 从已提交游标恢复暂停作业。
 * @param id 原重放作业编号。
 * @returns 恢复请求的完成信号。
 */
export function resumeArticleJob(id: number) {
  return apiRequest<void>('/api/article-jobs/' + id + '/resume', { method: 'POST' })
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

/** 等待重试或暂停的当前输入，恢复使用独立故障编号。 */
export interface ArticleFault {
  id: number
  detailId: number
  channelId: number
  attempts: number
  lastError: string
  nextAttemptAt: string | null
  inputTime: string
}

/** 读取当前输入故障，按稳定编号翻页。
 * @param after 前一页最后的隔离编号。
 * @returns 最多一百条仍需处置的记录。
 */
export function listArticleFaults(after: number) {
  return apiRequest<ArticleFault[]>('/api/article-faults' + buildQuery({ after }))
}

/** 仅恢复已核对的暂停版本。
 * @param id 隔离记录编号。
 * @returns 允许再次增量加工的确认。
 */
export function resumeArticleFault(id: number) {
  return apiRequest<void>('/api/article-faults/' + id + '/resume', { method: 'POST' })
}

/** 当前资源输入的详情拒写，操作编号在输入改变后失效。 */
export interface DetailFault {
  id: number
  sourceId: number
  channelId: number
  attempts: number
  lastError: string
  nextAttemptAt: string | null
  updatedAt: string
}

/** 按隔离编号查询详情写入故障。
 * @param after 前一页最后的隔离编号。
 * @returns 当前版本仍在退避或暂停的记录。
 */
export function listDetailFaults(after: number) {
  return apiRequest<DetailFault[]>('/api/detail-faults' + buildQuery({ after }))
}

/** 清除当前输入的暂停状态，等待后续轮次回填。
 * @param id 当前隔离编号。
 * @returns 恢复确认。
 */
export function resumeDetailFault(id: number) {
  return apiRequest<void>('/api/detail-faults/' + id + '/resume', { method: 'POST' })
}
