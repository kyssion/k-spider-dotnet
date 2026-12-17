import { useState, type ReactNode } from 'react'
import { useSearchParams } from 'react-router-dom'
import { PageHeader } from '../components/layout/PageHeader'
import { Card } from '../components/ui/Card'
import { Button, RefreshButton } from '../components/ui/Button'
import { Icon } from '../components/ui/Icon'
import { Dialog } from '../components/ui/Dialog'
import {
  DataTable,
  TableTime,
  TableToolbar,
  type DataTableColumn,
} from '../components/data/DataTable'
import { Pagination } from '../components/data/Pagination'
import { StatusBadge } from '../components/data/StatusBadge'
import { ErrorState } from '../components/feedback/ErrorState'
import { LoadingState } from '../components/feedback/LoadingState'
import { useCancelTask, useRetryTask, useTask, useTasks } from '../features/tasks/queries'
import { isApiError } from '../api/errors'
import { formatJson, truncate } from '../lib/format'
import { getTaskStatus, TASK_STATUSES } from '../lib/status'
import type { TaskView } from '../api/types'

/** 服务端分页固定页大小。 */
const PAGE_SIZE = 20
/** 终态不再提供取消入口；与后端状态机保持一致。 */
const TERMINAL = new Set(['success', 'abandoned', 'cancelled'])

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

/** 只展示可人工介入的失败状态。是否满足派发条件由服务端在提交时复核。 */
function canRetry(task: TaskView): boolean {
  return (
    task.taskType === 'channel_round' &&
    (task.status === 'push_failed' || task.status === 'run_failed')
  )
}

/**
 * 任务列表页。
 *
 * 支持按状态筛选和分页。详情、取消与失败重试共用一个右侧抽屉，
 * `?task=` 用于从总览直接定位最近失败的任务。
 */
export function TasksPage() {
  const [searchParams, setSearchParams] = useSearchParams()
  const page = positiveInt(searchParams.get('page'), 1)
  const status = searchParams.get('status') ?? undefined
  const tasks = useTasks({ page, pageSize: PAGE_SIZE, status })
  const cancel = useCancelTask()
  const retry = useRetryTask()
  const busy = cancel.isPending || retry.isPending
  // 只持有 ID，状态冲突后以刷新结果为准，避免旧行对象继续提供操作。
  const [selectedId, setSelectedId] = useState<number | null>(null)
  const taskId = selectedId ?? positiveInt(searchParams.get('task'), 0)
  const [retryId, setRetryId] = useState<number | null>(null)
  const [dispatchedId, setDispatchedId] = useState<number | null>(null)
  const [actionError, setActionError] = useState<string | null>(null)
  // 总览按更新时间排序，列表按 ID 排序。等本页返回后再补查，避免重复请求或误用翻页占位数据。
  const onPage = tasks.isPlaceholderData
    ? undefined
    : tasks.data?.items.find((item) => item.id === taskId)
  const detail = useTask(
    !taskId || onPage || tasks.isPending || tasks.isPlaceholderData ? null : taskId,
  )
  const activeTask = onPage ?? (detail.isError ? null : detail.data)
  const failure = activeTask && failureInfo(activeTask.extraJson)
  const confirmingRetry = activeTask && retryId === taskId && canRetry(activeTask)

  /** 列表入口和详情入口共用确认步骤，避免在操作切换时带入上次错误。 */
  function openTask(id: number, forRetry = false) {
    setSelectedId(id)
    setRetryId(forRetry ? id : null)
    setActionError(null)
    setDispatchedId(null)
  }

  /** 关闭对话框并清掉 URL 中的 task，避免刷新后重复弹出。 */
  function closeDialog() {
    setSelectedId(null)
    setRetryId(null)
    setActionError(null)
    if (searchParams.has('task')) {
      const next = new URLSearchParams(searchParams)
      next.delete('task')
      // 关闭后退回总览时，不应再经过刚关闭的抽屉。
      setSearchParams(next, { replace: true })
    }
  }

  /** 更新 URL 筛选/页码；筛选变化时回到第一页，避免空页。 */
  function updateParam(key: string, value: string | null) {
    const next = new URLSearchParams(searchParams)
    if (!value) {
      next.delete(key)
    } else {
      next.set(key, value)
    }
    if (key !== 'page') {
      next.delete('page')
    }
    setSearchParams(next)
  }

  /** 原任务可能离开当前筛选结果，用任务编号提供查看最新状态的入口。 */
  async function confirmRetry() {
    if (!activeTask || !confirmingRetry || busy) return
    setActionError(null)
    try {
      await retry.mutateAsync(activeTask.id)
      closeDialog()
      setDispatchedId(activeTask.id)
    } catch (error) {
      setActionError(isApiError(error) ? error.message : '未能确认派发结果，请先刷新任务状态')
    }
  }

  /** 二次确认后取消任务；成功后关闭并让列表重新拉取。 */
  async function confirmCancel() {
    if (!activeTask || busy) {
      return
    }
    setActionError(null)
    try {
      await cancel.mutateAsync({ id: activeTask.id, reason: '人工取消' })
      closeDialog()
    } catch (error) {
      setActionError(error instanceof Error ? error.message : '取消失败')
    }
  }

  /** 任务列；详情/额外字段保持截断，完整内容在对话框中查看。 */
  const columns: Array<DataTableColumn<TaskView>> = [
    {
      key: 'id',
      header: '任务',
      slot: 'title',
      render: (task) => (
        <>
          <span className="table-name font-mono">#{task.id}</span>
          <span className="table-meta">{task.taskType}</span>
        </>
      ),
    },
    {
      key: 'node',
      header: '节点',
      render: (task) => (
        <span className="font-mono text-xs" title={task.nodeId}>
          {task.nodeId.slice(0, 8)}
        </span>
      ),
    },
    {
      key: 'status',
      header: '状态',
      slot: 'status',
      render: (task) => <StatusBadge kind="task" status={task.status} />,
    },
    {
      key: 'detail',
      header: '任务包',
      render: (task) => (
        <span
          className="block truncate font-mono text-xs text-muted-foreground sm:max-w-[22vw]"
          title={task.taskDetailJson}
        >
          {truncate(task.taskDetailJson, 90)}
        </span>
      ),
    },
    {
      key: 'failure',
      header: '自动重试',
      render: (task) => failureInfo(task.extraJson).count,
    },
    {
      key: 'updated',
      header: '更新时间',
      slot: 'time',
      render: (task) => <TableTime value={task.updateTime} />,
    },
    {
      key: 'actions',
      header: '操作',
      slot: 'actions',
      render: (task) => (
        <div className="flex justify-end gap-1">
          <Button
            variant="ghost"
            size="sm"
            className="text-primary"
            onClick={() => openTask(task.id)}
          >
            详情
          </Button>
          {canRetry(task) && (
            <Button variant="outline" size="sm" onClick={() => openTask(task.id, true)}>
              重新执行
            </Button>
          )}
          {TERMINAL.has(task.status) ? null : (
            <Button
              variant="outline"
              size="sm"
              className="text-destructive hover:border-destructive hover:text-destructive"
              onClick={() => openTask(task.id)}
            >
              取消
            </Button>
          )}
        </div>
      ),
    },
  ]

  return (
    <div className="space-y-4 xl:space-y-5">
      <PageHeader
        title="任务管理"
        description="跟踪任务进度，查看执行详情与失败原因"
        actions={<RefreshButton busy={tasks.isFetching} onClick={() => void tasks.refetch()} />}
      />

      {dispatchedId !== null && (
        <div role="status" className="flex flex-wrap items-center gap-2 text-sm">
          <span>任务 #{dispatchedId} 已重新派发，执行结果请查看任务状态。</span>
          <Button
            variant="ghost"
            size="sm"
            className="text-primary"
            onClick={() => openTask(dispatchedId)}
          >
            查看任务
          </Button>
        </div>
      )}

      <Card className="overflow-hidden">
        <TableToolbar
          label="任务列表"
          icon="list"
          total={tasks.data?.total}
          filter={{
            value: status,
            options: TASK_STATUSES,
            labelFor: getTaskStatus,
            onChange: (value) => updateParam('status', value),
          }}
        />

        {tasks.isLoading ? (
          <LoadingState />
        ) : tasks.isError ? (
          <ErrorState message={tasks.error.message} onRetry={() => void tasks.refetch()} />
        ) : (
          <>
            <DataTable
              columns={columns}
              rows={tasks.data?.items ?? []}
              rowKey={(task) => task.id}
              emptyTitle={status ? '没有符合条件的任务' : '暂无任务'}
              emptyDescription={
                status ? '切换其他状态或选择全部状态' : '渠道开始调度后，任务记录会显示在这里'
              }
              ariaLabel="任务列表"
            />
            <Pagination
              page={tasks.data?.page ?? page}
              pageSize={tasks.data?.pageSize ?? PAGE_SIZE}
              total={tasks.data?.total ?? 0}
              onPageChange={(nextPage) => updateParam('page', String(nextPage))}
            />
          </>
        )}
      </Card>

      <Dialog
        open={taskId > 0}
        placement="right"
        busy={busy}
        title={`任务 #${activeTask?.id ?? taskId}`}
        onClose={closeDialog}
        footer={
          <>
            {actionError && (
              <p role="alert" className="w-full text-sm break-words text-destructive">
                {actionError}
              </p>
            )}
            {confirmingRetry && (
              <p className="w-full text-sm">
                {retryScope(activeTask)}保留自动重试次数，尚未到重试时间的资源会跳过。
              </p>
            )}
            <Button variant="ghost" disabled={busy} onClick={closeDialog}>
              关闭
            </Button>
            {activeTask &&
              canRetry(activeTask) &&
              (confirmingRetry ? (
                <Button loading={retry.isPending} onClick={() => void confirmRetry()}>
                  确认重新执行
                </Button>
              ) : (
                <Button disabled={busy} onClick={() => openTask(activeTask.id, true)}>
                  重新执行
                </Button>
              ))}
            {activeTask && retryId !== taskId && !TERMINAL.has(activeTask.status) && (
              <Button
                variant="danger"
                disabled={busy}
                loading={cancel.isPending}
                onClick={() => void confirmCancel()}
              >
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
                value={<span className="font-mono text-xs">{activeTask.nodeId}</span>}
              />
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
    </div>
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

/** 自动重试次数与本次失败原因用于确认前核对，历史异常字段仍可在原文中查看。 */
function failureInfo(extraJson: string): { count: number; reason?: string } {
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

/** 解析正整数 URL 参数；非法值回退默认页。 */
function positiveInt(value: string | null, fallback: number): number {
  const parsed = Number(value)
  return Number.isSafeInteger(parsed) && parsed > 0 ? parsed : fallback
}
