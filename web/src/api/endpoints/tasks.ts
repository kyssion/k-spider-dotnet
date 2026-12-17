import { apiRequest, buildQuery } from '../client'
import type { PageResponse, TaskView } from '../types'

/** 任务列表筛选；nodeId 使用 uuid 字符串。 */
export interface TaskListFilters {
  page: number
  pageSize: number
  status?: string
  nodeId?: string
}

/**
 * 分页查询任务。
 * @param filters 页码、页大小与可选状态/节点筛选。
 * @returns 任务分页结果。
 */
export function listTasks(filters: TaskListFilters): Promise<PageResponse<TaskView>> {
  const query = buildQuery({
    page: filters.page,
    pageSize: filters.pageSize,
    status: filters.status,
    nodeId: filters.nodeId,
  })
  return apiRequest<PageResponse<TaskView>>(`/api/tasks${query}`)
}

/**
 * 按主键读取任务，不受列表分页与状态筛选限制。
 * @param id 任务主键。
 * @returns 与列表行同形的最新任务详情。
 */
export function getTask(id: number): Promise<TaskView> {
  return apiRequest<TaskView>(`/api/tasks/${id}`)
}

/**
 * 触发一次原任务重派，快照和节点完全由服务端决定。
 * @param id 失败任务主键。
 * @returns 派发成功时无响应体，执行结果需查询任务状态。
 */
export function retryTask(id: number): Promise<void> {
  return apiRequest<void>(`/api/tasks/${id}/retry`, { method: 'POST' })
}

/**
 * 人工取消任务；终态任务会被后端拒绝。
 * @param id 任务主键。
 * @param reason 取消原因；为空时后端使用默认文案。
 * @returns 取消成功时无响应体。
 */
export function cancelTask(id: number, reason?: string): Promise<void> {
  const query = buildQuery({ reason })
  return apiRequest<void>(`/api/tasks/${id}/cancel${query}`, { method: 'POST' })
}
