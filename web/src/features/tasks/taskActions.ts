import { useState } from 'react'
import { isApiError, isConflict } from '../../api/errors'
import type { TaskView } from '../../api/types'
import { useTaskMutation } from './queries'

/** 终态不再提供取消入口；与后端状态机保持一致。 */
export const TERMINAL = new Set(['success', 'abandoned', 'cancelled'])

/** 只展示可人工介入的失败状态。是否满足派发条件由服务端在提交时复核。 */
export function canRetry(task: TaskView): boolean {
  return (
    task.taskType === 'channel_round' &&
    (task.status === 'push_failed' || task.status === 'run_failed')
  )
}

/** 自动重试次数与本次失败原因用于确认前核对，历史异常字段仍可在原文中查看。 */
export function failureInfo(extraJson: string): { count: number; reason?: string } {
  try {
    const parsed = JSON.parse(extraJson) as { fail_count?: unknown; last_error?: unknown }
    return {
      count: typeof parsed.fail_count === 'number' ? parsed.fail_count : 0,
      reason: typeof parsed.last_error === 'string' ? parsed.last_error : undefined,
    }
  } catch {
    return { count: 0 }
  }
}

/** 确认意图跟随抽屉的任务编号。状态刷新后即使不再能重试，也不能把原确认按钮变成取消操作。 */
export function useTaskActions(
  task: TaskView | null | undefined,
  initialRetry: boolean,
  onClose: (dispatchedId?: number) => void,
) {
  const mutation = useTaskMutation()
  const [retryRequested, setRetryRequested] = useState(initialRetry)
  const { isPending: busy, error } = mutation
  // 同一任务重读后仍可能是失败状态。冲突使两种确认同时失效，不能沿用旧确认或退回取消。
  const conflict = isConflict(error)
  const retryMode = retryRequested && !conflict
  const canCancel = task && !retryRequested && !conflict && !TERMINAL.has(task.status)

  /** 只有主动发起新确认才清除上次操作的冲突提示。 */
  function requestRetry() {
    mutation.reset()
    setRetryRequested(true)
  }

  /** 提交前用最新任务复核。只有当前抽屉还在时，成功回执才能关闭它。 */
  function confirm() {
    if (!task || busy || (retryMode ? !canRetry(task) : !canCancel)) return
    mutation.mutate(
      { id: task.id, retry: retryMode },
      {
        onSuccess: () => onClose(retryMode ? task.id : undefined),
      },
    )
  }

  const message =
    error &&
    (retryMode && !isApiError(error)
      ? '未能确认派发结果，请先刷新任务状态'
      : (error.message ?? '取消失败'))
  return { busy, retryMode, canCancel, message, requestRetry, confirm }
}
