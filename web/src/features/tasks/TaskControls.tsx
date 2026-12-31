import type { TaskView } from '../../api/types'
import { Button } from '../../components/ui/Button'
import { canRetry, TERMINAL } from './taskActions'

/** 打开详情或直接进入重试确认，行按钮和派发回执都不能直接触发写入。 */
export type OpenTask = (id: number, retry?: boolean) => void

/** 行权限仅由本次查询返回的任务决定，确认前抽屉还会按最新状态复核。 */
interface RowProps {
  task: TaskView
  onOpen: OpenTask
}

/** 详情与取消使用同一核对入口，只有重试会预选确认意图。 */
export function TaskRowActions({ task, onOpen }: RowProps) {
  const showDetail = () => onOpen(task.id)
  return (
    <div className="flex justify-end gap-1">
      <Button variant="ghost" size="sm" className="text-primary" onClick={showDetail}>
        详情
      </Button>
      {canRetry(task) && (
        <Button variant="outline" size="sm" onClick={() => onOpen(task.id, true)}>
          重新执行
        </Button>
      )}
      {!TERMINAL.has(task.status) && (
        <Button
          variant="outline"
          size="sm"
          className="text-destructive hover:border-destructive hover:text-destructive"
          onClick={showDetail}
        >
          取消
        </Button>
      )}
    </div>
  )
}

/** 派发成功后任务可能已移出筛选结果，回执只保留原编号。 */
interface NoticeProps {
  id: number
  onOpen: OpenTask
}

/** 派发回执不代表执行成功，跟踪时重新核对任务状态。 */
export function TaskDispatchNotice({ id, onOpen }: NoticeProps) {
  return (
    <div role="status" className="flex flex-wrap items-center gap-2 text-sm">
      <span>任务 #{id} 已重新派发，执行结果请查看任务状态。</span>
      <Button variant="ghost" size="sm" className="text-primary" onClick={() => onOpen(id)}>
        查看任务
      </Button>
    </div>
  )
}
