import { useState } from 'react'
import { useSearchParams } from 'react-router-dom'
import { Input } from '../components/ui/Input'
import { PageHeader } from '../components/layout/PageHeader'
import { Card } from '../components/ui/Card'
import { Button, RefreshButton } from '../components/ui/Button'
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
import { useTasks } from '../features/tasks/queries'
import { canRetry, failureInfo, TERMINAL } from '../features/tasks/taskActions'
import { TaskDrawer } from '../features/tasks/TaskDrawer'
import { truncate } from '../lib/format'
import { getTaskStatus, TASK_STATUSES } from '../lib/status'
import { listParams, positiveInt, UUID } from '../lib/listParams'
import type { TaskView } from '../api/types'

/** 服务端分页固定页大小。 */
const PAGE_SIZE = 20

/**
 * 任务列表页。
 *
 * 支持按状态筛选和分页。详情、取消与失败重试共用一个右侧抽屉，
 * `?task=` 用于从总览直接定位最近失败的任务。
 */
export function TasksPage() {
  const [searchParams, setSearchParams] = useSearchParams()
  const page = positiveInt(searchParams.get('page')) ?? 1
  const status = searchParams.get('status') ?? undefined
  const nodeId = searchParams.get('nodeId') || undefined
  const valid = !nodeId || UUID.test(nodeId)
  const tasks = useTasks({ page, pageSize: PAGE_SIZE, status, nodeId }, valid)
  // 行操作只属于打开时的列表。回退时立即丢弃，前进到同一筛选也不能重新激活旧的确认。
  const scope = searchParams.toString()
  const [selected, setSelected] = useState<{ id: number; retry: boolean; scope: string }>()
  if (selected && selected.scope !== scope) setSelected(undefined)
  const [dispatchedId, setDispatchedId] = useState<number | null>(null)
  const taskId = selected?.id ?? positiveInt(searchParams.get('task')) ?? 0
  const onPage = tasks.isError ? undefined : tasks.data?.items.find((item) => item.id === taskId)

  /** 列表与重新派发后的跟踪链接共用入口。 */
  function openTask(id: number, retry = false) {
    setSelected({ id, retry, scope })
    setDispatchedId(null)
  }

  /** 只清除任务定位参数，保持节点、状态和页码。重试成功后仍可按编号跟踪已移出列表的任务。 */
  function closeDialog(dispatched?: number) {
    setSelected(undefined)
    if (dispatched) setDispatchedId(dispatched)
    if (searchParams.has('task')) {
      const next = new URLSearchParams(searchParams)
      next.delete('task')
      // 关闭后退回总览时，不应再经过刚关闭的抽屉。
      setSearchParams(next, { replace: true })
    }
  }

  const updateParam = (key: string, value: string | null) =>
    setSearchParams(listParams(searchParams, key, value))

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
        actions={
          valid && <RefreshButton busy={tasks.isFetching} onClick={() => void tasks.refetch()} />
        }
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

        <form
          key={nodeId ?? ''}
          className="flex flex-wrap items-end gap-3 border-t p-4"
          onSubmit={(event) => {
            event.preventDefault()
            updateParam('nodeId', String(new FormData(event.currentTarget).get('nodeId')).trim())
          }}
        >
          <div className="min-w-0 flex-1">
            <Input
              name="nodeId"
              label="节点编号"
              placeholder="全部节点，或输入完整 UUID"
              defaultValue={nodeId}
              error={valid ? undefined : '节点编号无效，请输入完整 UUID 或清空筛选'}
            />
          </div>
          <Button type="submit">筛选节点</Button>
          {nodeId && (
            <Button variant="outline" onClick={() => updateParam('nodeId', null)}>
              清空节点
            </Button>
          )}
        </form>
        {!valid ? null : tasks.isLoading ? (
          <LoadingState />
        ) : tasks.isError ? (
          <ErrorState message={tasks.error.message} onRetry={() => void tasks.refetch()} />
        ) : (
          <>
            <DataTable
              columns={columns}
              rows={tasks.data?.items ?? []}
              rowKey={(task) => task.id}
              emptyTitle={status || nodeId ? '没有符合条件的任务' : '暂无任务'}
              emptyDescription={
                status || nodeId
                  ? '请核对节点编号或切换状态'
                  : '渠道开始调度后，任务记录会显示在这里'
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

      {taskId > 0 && (
        <TaskDrawer
          key={scope + ':' + taskId}
          id={taskId}
          row={onPage}
          waiting={valid && tasks.isPending}
          initialRetry={selected?.retry ?? false}
          onClose={closeDialog}
        />
      )}
    </div>
  )
}
