import type { QueryClient, QueryKey } from '@tanstack/react-query'
import type { ArticleFilters, JobFilters } from '../api/endpoints/operations'
import type { SourceFilters } from '../api/endpoints/raw-data'
import type { ChannelListFilters } from '../api/endpoints/channels'
import type { TaskListFilters } from '../api/endpoints/tasks'

/**
 * TanStack Query 的 key 工厂。
 *
 * 所有 key 集中在这里，避免页面与 mutation 各自拼字符串导致失效范围不一致。
 * 列表 key 包含完整筛选对象，筛选变化自然触发新查询。
 */
export const queryKeys = {
  /** 总览统计；配置维护后更新渠道计数。 */
  overview: ['overview'] as const,
  channels: {
    /** 渠道相关全部查询的前缀，用于批量失效。 */
    all: ['channels'] as const,
    list: (filters: ChannelListFilters) => ['channels', 'list', filters] as const,
    detail: (id: number) => ['channels', 'detail', id] as const,
    adapters: ['channels', 'adapters'] as const,
    catalog: ['channels', 'adapter-catalog'] as const,
    categories: ['channels', 'categories'] as const,
  },
  rawData: {
    all: ['raw-data'] as const,
    sources: (filters: SourceFilters) => ['raw-data', 'sources', filters] as const,
    source: (id: number) => ['raw-data', 'source', id] as const,
    details: (id: number, page: number) => ['raw-data', 'details', id, page] as const,
    detail: (id: number) => ['raw-data', 'detail', id] as const,
  },
  tasks: {
    /** 任务相关全部查询的前缀，取消任务后统一失效。 */
    all: ['tasks'] as const,
    list: (filters: TaskListFilters) => ['tasks', 'list', filters] as const,
    detail: (id: number | null) => ['tasks', 'detail', id] as const,
  },
  nodes: ['nodes'] as const,
  articles: {
    list: (filters: ArticleFilters) => ['articles', 'list', filters] as const,
    detail: (id: number) => ['articles', 'detail', id] as const,
    jobs: ['articles', 'jobs'] as const,
    history: (filters: JobFilters) => ['articles', 'jobs', filters] as const,
  },
  // 全量统计只由质量面板刷新，和运行指标的轮询、写入失效分开。
  articleQuality: ['article-quality'] as const,
  operations: ['operations'] as const,
  trends: (period: string) => ['operations', 'trends', period] as const,
  /** 按游标分页，复用运行保障前缀统一失效。
   * @param kind 区分详情和文章写入，避免同编号命中错误缓存。
   * @param after 前一页最后的隔离编号。
   * @returns 当前批次的缓存键。
   */
  faults: (kind: 'article' | 'detail', after: number) =>
    ['operations', 'faults', kind, after] as const,
}

/**
 * 一次写入可能影响多个页面，统一等待相关查询刷新，具体范围由各业务操作决定。
 * @param client 当前控制台实例的缓存。
 * @param keys 需要失效的查询前缀。
 * @returns 全部活动查询的刷新完成信号。
 */
export function invalidateQueries(client: QueryClient, ...keys: QueryKey[]) {
  return Promise.all(keys.map((queryKey) => client.invalidateQueries({ queryKey })))
}
