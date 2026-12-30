import type { ReactNode } from 'react'
import { Link } from 'react-router-dom'
import type { TaskView } from '../../api/types'
import { isApiError } from '../../api/errors'
import { TableTime } from '../../components/data/DataTable'
import { StatusBadge } from '../../components/data/StatusBadge'
import { ErrorState } from '../../components/feedback/ErrorState'
import { LoadingState } from '../../components/feedback/LoadingState'
import { Button } from '../../components/ui/Button'
import { Dialog } from '../../components/ui/Dialog'
import { Icon } from '../../components/ui/Icon'
import { diagnosisPath, nodeTasksPath, taskChannel } from '../../lib/diagnostics'
import { formatJson } from '../../lib/format'
import { useTask } from './queries'
import { canRetry, failureInfo, useTaskActions } from './taskActions'
import { TaskHostReview } from './TaskHostReview'

/** 当前页可用时直接复用，列表加载失败或筛选无效时仍可通过任务编号打开详情。 */
interface Props {
  id: number
  row?: TaskView
  waiting: boolean
  initialRetry: boolean
  /** 只有重新派发成功才回传编号。 */
  onClose: (dispatchedId?: number) => void
}

/** 老任务没有快照，确认时应提示会读取当前渠道配置。完整性仍由服务端校验。 */
function retryScope(task: TaskView): string {
  try {
    const detail = JSON.parse(task.taskDetailJson) as { execution?: unknown }
    return detail.execution
      ? '将按原任务配置重新执行。'
      : '该任务没有配置快照，将读取渠道当前配置。'
  } catch {
    return '无法读取原任务配置，提交时将由服务端复核。'
  }
}

/** 按查询范围和任务编号隔离操作状态，同范围刷新时保留确认步骤。 */
export function TaskDrawer({ id, row, waiting, initialRetry, onClose }: Props) {
  const detail = useTask(row || waiting ? null : id)
  // 冲突重读可能使任务移出当前筛选。详情刷新期间不把失效缓存当作新的操作依据。
  const activeTask = row ?? (detail.isError || detail.isFetching ? null : detail.data)
  const channelId =
    activeTask?.taskType === 'channel_round' ? taskChannel(activeTask.taskDetailJson) : undefined
  const failure = activeTask && failureInfo(activeTask.extraJson)
  const { busy, retryMode, canCancel, message, requestRetry, confirm } = useTaskActions(
    activeTask,
    initialRetry,
    onClose,
  )
  const confirmingRetry = activeTask && retryMode && canRetry(activeTask)
  const close = () => onClose()

  return (
    <Dialog
      open
      placement="right"
      busy={busy}
      title={`任务 #${id}`}
      onClose={close}
      footer={
        <>
          {message && (
            <p role="alert" className="w-full text-sm break-words text-destructive">
              {message}
            </p>
          )}
          {confirmingRetry && (
            <p className="w-full text-sm">
              {retryScope(activeTask)}保留自动重试次数，尚未到重试时间的资源会跳过。
            </p>
          )}
          <Button variant="ghost" disabled={busy} onClick={close}>
            关闭
          </Button>
          {activeTask &&
            canRetry(activeTask) &&
            (confirmingRetry ? (
              <Button loading={busy} onClick={confirm}>
                确认重新执行
              </Button>
            ) : (
              <Button disabled={busy} onClick={requestRetry}>
                重新执行
              </Button>
            ))}
          {canCancel && (
            <Button variant="danger" loading={busy} onClick={confirm}>
              确认取消
            </Button>
          )}
        </>
      }
    >
      {activeTask ? (
        <div className="space-y-5">
          <div className="flex items-center gap-3">
            <StatusBadge kind="task" status={activeTask.status} />
            <span className="font-mono text-[13px] text-muted-foreground">
              {activeTask.taskType}
            </span>
          </div>
          <div className="space-y-2 border-y py-4">
            <Info
              label="节点"
              value={
                busy ? (
                  activeTask.nodeId
                ) : (
                  <Link
                    className="panel-link font-mono text-xs"
                    onClick={close}
                    to={nodeTasksPath(activeTask.nodeId)}
                  >
                    {activeTask.nodeId}
                  </Link>
                )
              }
            />
            {channelId && !busy && (
              <Info
                label="所属渠道"
                value={
                  <Link className="panel-link" to={diagnosisPath(channelId)}>
                    渠道 #{channelId} 运行诊断
                  </Link>
                }
              />
            )}
            <Info label="创建时间" value={<TableTime value={activeTask.createTime} absolute />} />
            <Info label="更新时间" value={<TableTime value={activeTask.updateTime} absolute />} />
            <Info label="自动重试次数" value={failure?.count} />
            {failure?.reason && canRetry(activeTask) && (
              <Info
                label="失败原因"
                value={<span className="text-destructive">{failure.reason}</span>}
              />
            )}
          </div>
          {channelId && !busy && activeTask.status === 'run_failed' && (
            <TaskHostReview key={activeTask.id} json={activeTask.taskDetailJson} />
          )}
          <JsonBlock title="task_detail" value={activeTask.taskDetailJson} />
          <JsonBlock title="extra" value={activeTask.extraJson} />
        </div>
      ) : detail.isError ? (
        <ErrorState
          title="任务详情加载失败"
          message={
            isApiError(detail.error) && detail.error.status === 404
              ? '任务不存在或已被移除'
              : detail.error.message
          }
          onRetry={() => void detail.refetch()}
        />
      ) : (
        <LoadingState label="正在加载任务详情…" />
      )}
    </Dialog>
  )
}

/** 对话框字段行。 */
function Info({ label, value }: { label: string; value: ReactNode }) {
  return (
    <div className="flex items-center justify-between gap-3 text-[13px]">
      <span className="shrink-0 text-muted-foreground">{label}</span>
      <span className="text-right break-all">{value}</span>
    </div>
  )
}

/** JSON 只读块；不允许注入 HTML。 */
function JsonBlock({ title, value }: { title: string; value: string }) {
  return (
    <div>
      <p className="mb-2 flex items-center gap-2 font-mono text-[13px] font-medium">
        <Icon name="code" className="text-primary" />
        {title}
      </p>
      <pre className="code-block">{formatJson(value)}</pre>
    </div>
  )
}
