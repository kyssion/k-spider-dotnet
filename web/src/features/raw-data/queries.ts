import { useQuery, useQueryClient, useIsFetching } from '@tanstack/react-query'
import { listSources, listDetails, readRaw, type SourceFilters } from '../../api/endpoints/raw-data'
import { queryKeys } from '../../lib/query-keys'

/** 变更筛选后不保留旧结果，避免把其他渠道的资源误认成当前资源。 */
export function useSources(filters: SourceFilters) {
  return useQuery({
    queryKey: queryKeys.rawData.sources(filters),
    queryFn: () => listSources(filters),
  })
}

/** 每个资源的详情独立分页。 */
export function useDetails(id: number, page: number) {
  return useQuery({
    queryKey: queryKeys.rawData.details(id, page),
    queryFn: () => listDetails(id, page),
  })
}

/** 只保留当前阅读的载荷，卸载组件即回收。 */
export function useRaw(id: number, isDetail: boolean) {
  return useQuery({
    queryKey: isDetail ? queryKeys.rawData.detail(id) : queryKeys.rawData.source(id),
    queryFn: ({ signal }) => readRaw(isDetail ? 'details' : 'sources', id, signal),
    gcTime: 0,
  })
}

/** 刷新资源列表与当前阅读面板，只重新请求可见的记录。 */
export function useRefreshRaw() {
  const client = useQueryClient()
  const filter = { queryKey: queryKeys.rawData.all }
  return { busy: useIsFetching(filter) > 0, refresh: () => client.invalidateQueries(filter) }
}
