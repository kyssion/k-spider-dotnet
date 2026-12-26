import { skipToken, useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import {
  cancelTask,
  getTask,
  listTasks,
  retryTask,
  type TaskListFilters,
} from '../../api/endpoints/tasks'
import { queryKeys } from '../../lib/query-keys'

/** 任务按完整范围查询。换节点和翻页时不保留旧行，避免误点其他节点的取消或重派。 */
export function useTasks(filters: TaskListFilters, valid = true) {
  return useQuery({
    queryKey: queryKeys.tasks.list(filters),
    queryFn: valid ? () => listTasks(filters) : skipToken,
  })
}

/** 仅在目标不在当前页时按 ID 补查；不沿用上一个任务的详情或操作入口。 */
export function useTask(id: number | null) {
  return useQuery({
    queryKey: queryKeys.tasks.detail(id),
    queryFn: id === null ? skipToken : () => getTask(id),
  })
}

/** 手动操作只提交一次。下行失败或任务状态冲突时，列表、详情和总览也可能已经变化。 */
export function useRetryTask() {
  const queryClient = useQueryClient()
  return useMutation({
    mutationFn: retryTask,
    retry: false,
    onSettled: async () => {
      await Promise.all([
        queryClient.invalidateQueries({ queryKey: queryKeys.tasks.all }),
        queryClient.invalidateQueries({ queryKey: queryKeys.overview }),
        queryClient.invalidateQueries({ queryKey: queryKeys.operations }),
      ])
    },
  })
}

/** 取消任务；成功后失效任务列表与详情。 */
export function useCancelTask() {
  const queryClient = useQueryClient()
  return useMutation({
    mutationFn: (input: { id: number; reason?: string }) => cancelTask(input.id, input.reason),
    onSuccess: () =>
      Promise.all([
        queryClient.invalidateQueries({ queryKey: queryKeys.tasks.all }),
        queryClient.invalidateQueries({ queryKey: queryKeys.overview }),
        queryClient.invalidateQueries({ queryKey: queryKeys.operations }),
      ]),
  })
}
