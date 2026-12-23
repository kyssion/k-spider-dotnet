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
import { isApiError } from '../../api/errors'
import { queryKeys } from '../../lib/query-keys'

/** 渠道列表；placeholderData 保留上一页，翻页时不闪空表。 */
export function useChannels(filters: ChannelListFilters) {
  return useQuery({
    queryKey: queryKeys.channels.list(filters),
    queryFn: () => listChannels(filters),
    placeholderData: (previous) => previous,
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

/** 暂停渠道；成功后失效渠道全部查询（列表+详情）。 */
export function usePauseChannel() {
  const queryClient = useQueryClient()
  return useMutation({
    mutationFn: (id: number) => pauseChannel(id),
    onSuccess: () => queryClient.invalidateQueries({ queryKey: queryKeys.channels.all }),
  })
}

/** 恢复渠道；成功后失效渠道全部查询。 */
export function useResumeChannel() {
  const queryClient = useQueryClient()
  return useMutation({
    mutationFn: (id: number) => resumeChannel(id),
    onSuccess: () => queryClient.invalidateQueries({ queryKey: queryKeys.channels.all }),
  })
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
      await Promise.all(
        [queryKeys.channels.all, queryKeys.rawData.all, queryKeys.overview].map((queryKey) =>
          client.invalidateQueries({ queryKey }),
        ),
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
    onSuccess: () =>
      Promise.all([
        client.invalidateQueries({ queryKey: queryKeys.tasks.all }),
        client.invalidateQueries({ queryKey: queryKeys.overview }),
      ]),
  })
}
