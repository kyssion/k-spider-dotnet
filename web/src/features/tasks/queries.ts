import { skipToken, useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { cancelTask, getTask, listTasks, type TaskListFilters } from '../../api/endpoints/tasks'
import { queryKeys } from '../../lib/query-keys'

/** 任务列表；保留上一页数据避免分页闪烁。 */
export function useTasks(filters: TaskListFilters) {
  return useQuery({
    queryKey: queryKeys.tasks.list(filters),
    queryFn: () => listTasks(filters),
    placeholderData: (previous) => previous,
  })
}

/** 仅在目标不在当前页时按 ID 补查；不沿用上一个任务的详情或操作入口。 */
export function useTask(id: number | null) {
  return useQuery({
    queryKey: queryKeys.tasks.detail(id),
    queryFn: id === null ? skipToken : () => getTask(id),
  })
}

/** 取消任务；成功后失效任务列表与详情。 */
export function useCancelTask() {
  const queryClient = useQueryClient()
  return useMutation({
    mutationFn: (input: { id: number; reason?: string }) => cancelTask(input.id, input.reason),
    onSuccess: () => queryClient.invalidateQueries({ queryKey: queryKeys.tasks.all }),
  })
}
