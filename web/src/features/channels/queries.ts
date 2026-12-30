import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import {
  getChannel,
  getAdapterCatalog,
  listAdapters,
  writeConfiguration,
  listChannelCategories,
  listChannels,
  pauseChannel,
  runChannel,
  resumeChannel,
  type ChannelListFilters,
} from '../../api/endpoints/channels'
import { isApiError, isConflict } from '../../api/errors'
import { invalidateQueries, queryKeys } from '../../lib/query-keys'

/** 只在同一范围翻页时保留旧行，防止新分类或状态下仍能操作上次筛选的渠道。 */
export function useChannels(filters: ChannelListFilters) {
  return useQuery({
    queryKey: queryKeys.channels.list(filters),
    queryFn: () => listChannels(filters),
    placeholderData: (previous, query) => {
      const before = query?.queryKey[2]
      return before &&
        before.categoryId === filters.categoryId &&
        before.status === filters.status &&
        before.pageSize === filters.pageSize
        ? previous
        : undefined
    },
  })
}

/** 渠道详情；id 非法时不发请求。 */
export function useChannel(id: number) {
  return useQuery({
    queryKey: queryKeys.channels.detail(id),
    queryFn: () => getChannel(id),
    enabled: Number.isFinite(id) && id > 0,
  })
}

/** 分类树；变化频率低，缓存 60s。 */
export function useChannelCategories() {
  return useQuery({
    queryKey: queryKeys.channels.categories,
    queryFn: listChannelCategories,
    staleTime: 60_000,
  })
}

/** 暂停和恢复共用失效范围。冲突后以最新状态决定入口，原确认不能沿用。 */
function useChannelCommand(command: (id: number) => Promise<void>) {
  const client = useQueryClient()
  return useMutation({
    // TanStack Query 还提供第二个上下文参数，端点只接收渠道编号。
    mutationFn: (id: number) => command(id),
    onSettled: (_, error) => {
      if (!error || isConflict(error))
        return client.invalidateQueries({ queryKey: queryKeys.channels.all })
    },
  })
}

/** 暂停渠道，失败时由确认框保留操作上下文。 */
export function usePauseChannel() {
  return useChannelCommand(pauseChannel)
}

/** 恢复渠道，服务端仍会校验当前状态。 */
export function useResumeChannel() {
  return useChannelCommand(resumeChannel)
}

/** 分类操作无需等待适配器目录。 */
export function useAdapters(enabled: boolean) {
  return useQuery({ queryKey: queryKeys.channels.adapters, queryFn: listAdapters, enabled })
}

/** 冲突可能来自另一操作者，保留草稿并刷新受影响的读模型。 */
export function useWriteConfiguration() {
  const client = useQueryClient()
  return useMutation({
    mutationFn: writeConfiguration,
    onSettled: async (_, error) => {
      if (error && !(isApiError(error) && [404, 409].includes(error.status))) return
      await invalidateQueries(
        client,
        queryKeys.channels.all,
        queryKeys.rawData.all,
        queryKeys.overview,
      )
    },
  })
}

/** 目录展示在线快照，页面可见时定期更新，渠道表单也据此预览可用节点。 */
export function useAdapterCatalog() {
  return useQuery({
    queryKey: queryKeys.channels.catalog,
    queryFn: getAdapterCatalog,
    refetchInterval: 15000,
  })
}

/** 手动建单共享调度进度，同步更新任务与总览缓存。 */
export function useRunChannel() {
  const client = useQueryClient()
  return useMutation({
    mutationFn: runChannel,
    onSuccess: () => invalidateQueries(client, queryKeys.tasks.all, queryKeys.overview),
  })
}
