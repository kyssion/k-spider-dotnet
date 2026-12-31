import {
  apiCommand,
  apiDetail,
  apiReceipt,
  apiRequest,
  apiPage,
  apiRows,
  buildQuery,
  targetId,
} from '../client'
import { ApiError } from '../errors'
import { isPositiveInt, UUID } from '../../lib/listParams'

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
  /** 仅原文有可靠时间时提供，历史结果可能为空。 */
  publishedAt: string | null
  /** 关键词命中附近的纯文本，单篇接口不返回片段。 */
  matchContext: string | null
  body?: string | null
}

/** 文章筛选条件在地址栏保留，分页不改变筛选。 */
export interface ArticleFilters {
  page: number
  publishedFrom?: string
  publishedTo?: string
  q: string
  /** 仅用作查询参数，原样传给服务端校验，避免 bigint 在浏览器中被舍入。 */
  channelId?: string
  status: string
}

/** 重放任务按详情编号续做，完成的范围仍可能包含解析失败。 */
interface JobResponse {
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
export async function resumeHost(id: string) {
  if (typeof id !== 'string' || !UUID.test(id))
    throw new ApiError(400, 'validation', '主机核对编号无效')
  return apiCommand('/api/host-reviews/' + id + '/resume')
}

/** 保留日志键与规则名，定位一律取服务端给出的编号。 */
export interface MonitorAlert {
  key: string
  code: string
  severity: 'critical' | 'warning'
  message: string
  channelId?: number | null
  taskIds?: number[] | null
  sourceId?: number | null
  jobId?: number | null
  host?: string | null
}

/** 每个渠道仅一行。空值表示缺少分母、有效延迟或待核对样例。 */
export interface ChannelArticleQuality {
  channelId: number
  name: string
  sources: number
  sourceFailures: number
  details: number
  readable: number
  failed: number
  waiting: number
  unsupported: number
  readableRate: number | null
  lagP95Ms: number | null
  sampleSourceId: number | null
  sampleDetailId: number | null
}

/** 仅按需查询存量，收起面板时允许取消聚合。
 * @param signal 当前查询的取消信号。
 * @returns 含空渠道的质量快照。
 */
export function getArticleQuality(signal: AbortSignal) {
  return apiRequest<ChannelArticleQuality[]>('/api/operations/article-quality', { signal })
}

/** 缺测保留时间轴位置，单项为空时不补零。 */
export interface MonitorPoint {
  bucket: string
  sampledAt: string | null
  alerts: number | null
  onlineNodes: number | null
  runningTasks: number | null
  pending: number | null
  failedArticles: number | null
  queuedJobs: number | null
}

/**
 * 窗口与采样精度由管理端限定，浏览器不对时间分组。
 * @param period 可用的历史窗口。
 * @returns 已按时段起点升序排列的汇总点。
 */
export function getTrends(period: '24h' | '7d') {
  return apiRequest<MonitorPoint[]>('/api/operations/trends?window=' + period)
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
  alertItems?: MonitorAlert[]
}

/**
 * 检索文章标题与正文。
 * @param filters 用户提交的筛选及页码。
 * @param signal 最后一位读者离开时撤销检索。
 * @returns 不含正文的结果页。
 */
export function listArticles(filters: ArticleFilters, signal?: AbortSignal) {
  return apiPage<Article>(
    '/api/articles' + buildQuery({ ...filters, pageSize: 20 }),
    { signal },
    filters.page,
  )
}

/**
 * 按文章主键查看文本。
 * @param id 文章编号。
 * @returns 包含正文或解析失败原因的记录。
 */
export function getArticle(id: number) {
  return apiDetail<Article>('/api/articles', id)
}

/** 作业过滤字段和页码同步写入地址栏，支持刷新后继续追踪。 */
export interface JobFilters {
  id: string
  kind: string
  status: string
  page: number
}

/** 作业列表只向页面交付已核对的位置和可用的恢复目标。 */
export type ArticleJob = ReturnType<typeof readJob>

/**
 * 零游标表示尚未开始。已完成时允许停在末条，暂停时必须还有下一条。
 * @param job 已通过主键校验的原始作业。
 * @returns 带恢复快照的展示行，区间无法核对时清空位置。
 */
function readJob(job: JobResponse) {
  const { id, fromId, toId, lastId, status, updatedAt } = job
  if (job.kind !== 'replay') return { ...job, resume: null }
  if (
    !isPositiveInt(fromId) ||
    !isPositiveInt(toId) ||
    fromId > toId ||
    (lastId !== 0 && (!isPositiveInt(lastId) || lastId < fromId || lastId > toId)) ||
    (status === 'paused' && lastId === toId)
  ) {
    // 仅屏蔽这一行的失真位置。不能用舍入后的区间展示或确认，也不能丢掉同页其他作业。
    return { ...job, fromId: null, toId: null, lastId: null, resume: null }
  }
  // 暂停时 lastId 严格小于安全上界，先核对再加一。保留更新时间原文，避免丢失微秒。
  const resume =
    status === 'paused'
      ? {
          id,
          nextId: lastId === 0 ? fromId : lastId + 1,
          version: JSON.stringify([id, fromId, toId, lastId, updatedAt]),
        }
      : null
  return { ...job, resume }
}

/** 服务端先筛选再分页，避免增量记录挤出重放。
 * @param filters 当前作业筛选条件。
 * @returns 保留范围内的作业页。
 */
export async function listArticleJobs(filters: JobFilters) {
  const page = await apiPage<JobResponse>(
    '/api/article-jobs/history' + buildQuery({ ...filters, pageSize: 10 }),
  )
  return { ...page, items: page.items.map(readJob) }
}

/** 从已提交游标恢复暂停作业。
 * @param id 原重放作业编号。
 * @returns 恢复请求的完成信号。
 */
export async function resumeArticleJob(id: number) {
  return apiCommand('/api/article-jobs/' + targetId(id) + '/resume')
}

/**
 * 登记重放请求，不等待独立工作进程执行。
 * @param range 经用户确认的详情编号闭区间。
 * @param range.fromId 起始详情编号。
 * @param range.toId 结束详情编号。
 * @param range.requestId 同一次确认的重试共用编号。
 * @returns 可用于追踪进度的作业编号。
 */
export async function replayArticles(range: { fromId: number; toId: number; requestId: string }) {
  targetId(range.fromId)
  targetId(range.toId)
  return apiReceipt('/api/article-jobs', 202, 'id', range)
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
  return apiRows<ArticleFault>('/api/article-faults' + buildQuery({ after }))
}

/** 仅恢复已核对的暂停版本。
 * @param id 隔离记录编号。
 * @returns 允许再次增量加工的确认。
 */
export async function resumeArticleFault(id: number) {
  return apiCommand('/api/article-faults/' + targetId(id) + '/resume')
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
  return apiRows<DetailFault>('/api/detail-faults' + buildQuery({ after }))
}

/** 清除当前输入的暂停状态，等待后续轮次回填。
 * @param id 当前隔离编号。
 * @returns 恢复确认。
 */
export async function resumeDetailFault(id: number) {
  return apiCommand('/api/detail-faults/' + targetId(id) + '/resume')
}
