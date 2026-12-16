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
import { useCancelTask, useTask, useTasks } from '../features/tasks/queries'
import { isApiError } from '../api/errors'
import { formatJson, truncate } from '../lib/format'
import { getTaskStatus, TASK_STATUSES } from '../lib/status'
import type { TaskView } from '../api/types'

/** 服务端分页固定页大小。 */
const PAGE_SIZE = 20
/** 终态不再提供取消入口；与后端状态机保持一致。 */
const TERMINAL = new Set(['success', 'abandoned', 'cancelled'])

/**
 * 任务列表页。
 *
 * 支持按状态筛选、分页与取消；详情/取消共用一个右侧抽屉，
 * `?task=` 用于从总览直接定位最近失败的任务。
 */
export function TasksPage() {
  const [searchParams, setSearchParams] = useSearchParams()
  const page = positiveInt(searchParams.get('page'), 1)
  const status = searchParams.get('status') ?? undefined
  const taskId = positiveInt(searchParams.get('task'), 0)
  const tasks = useTasks({ page, pageSize: PAGE_SIZE, status })
  const cancel = useCancelTask()
  // 用户手动点开的任务；URL 指定的任务只作为派生值，二者合并为 activeTask。
  const [selected, setSelected] = useState<TaskView | null>(null)
  const [actionError, setActionError] = useState<string | null>(null)
  // 总览按更新时间排序，列表按 ID 排序。等本页返回后再补查，避免重复请求或误用翻页占位数据。
  const onPage = tasks.isPlaceholderData
    ? undefined
    : tasks.data?.items.find((item) => item.id === taskId)
  const detail = useTask(
    !taskId || onPage || tasks.isPending || tasks.isPlaceholderData ? null : taskId,
  )
  const activeTask = selected ?? onPage ?? (detail.isError ? null : detail.data)

  /** 关闭对话框并清掉 URL 中的 task，避免刷新后重复弹出。 */
  function closeDialog() {
    setSelected(null)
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

  /** 二次确认后取消任务；成功后关闭并让列表重新拉取。 */
  async function confirmCancel() {
    if (!activeTask) {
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
      header: '失败次数',
      render: (task) => failCount(task.extraJson),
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
            onClick={() => setSelected(task)}
          >
            详情
          </Button>
          {TERMINAL.has(task.status) ? null : (
            <Button
              variant="outline"
              size="sm"
              className="text-destructive hover:border-destructive hover:text-destructive"
              onClick={() => setSelected(task)}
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
        open={selected !== null || taskId > 0}
        placement="right"
        busy={cancel.isPending}
        title={`任务 #${activeTask?.id ?? taskId}`}
        onClose={closeDialog}
        footer={
          <>
            {actionError && (
              <p role="alert" className="w-full text-sm break-words text-destructive">
                {actionError}
              </p>
            )}
            <Button variant="ghost" disabled={cancel.isPending} onClick={closeDialog}>
              关闭
            </Button>
            {activeTask && !TERMINAL.has(activeTask.status) && (
              <Button
                variant="danger"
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
              <Info label="失败次数" value={failCount(activeTask.extraJson)} />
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

/** 从 extra 解析 fail_count；脏数据回退 0。 */
function failCount(extraJson: string): number {
  try {
    const parsed = JSON.parse(extraJson) as { fail_count?: unknown }
    return typeof parsed.fail_count === 'number' ? parsed.fail_count : 0
  } catch {
    return 0
  }
}

/** 解析正整数 URL 参数；非法值回退默认页。 */
function positiveInt(value: string | null, fallback: number): number {
  const parsed = Number(value)
  return Number.isSafeInteger(parsed) && parsed > 0 ? parsed : fallback
}
