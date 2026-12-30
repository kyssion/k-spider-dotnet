import { skipToken, useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import {
  cancelTask,
  getTask,
  listTasks,
  retryTask,
  type TaskListFilters,
} from '../../api/endpoints/tasks'
import { isConflict } from '../../api/errors'
import { invalidateQueries, queryKeys } from '../../lib/query-keys'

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

/** 重新派发失败也可能已换代。取消成功或冲突时等待重读完成，始终不重发写请求。 */
export function useTaskMutation() {
  const client = useQueryClient()
  return useMutation({
    mutationFn: ({ id, retry }: { id: number; retry: boolean }) =>
      retry ? retryTask(id) : cancelTask(id, '人工取消'),
    retry: false,
    onSettled: (_, error, { retry }) => {
      if (error && !retry && !isConflict(error)) return
      return invalidateQueries(
        client,
        queryKeys.tasks.all,
        queryKeys.overview,
        queryKeys.operations,
      )
    },
  })
}
