import { useState } from 'react'
import { useListNavigation, useScopedSelection } from '../lib/useListParams'
import { Input } from '../components/ui/Input'
import { PageHeader } from '../components/layout/PageHeader'
import { Card } from '../components/ui/Card'
import { Button, RefreshButton } from '../components/ui/Button'
import { TableToolbar } from '../components/data/DataTable'
import { Pagination } from '../components/data/Pagination'
import { ErrorState } from '../components/feedback/ErrorState'
import { LoadingState } from '../components/feedback/LoadingState'
import { useTasks } from '../features/tasks/queries'
import { TaskDrawer } from '../features/tasks/TaskDrawer'
import { TaskTable } from '../features/tasks/TaskTable'
import { TaskDispatchNotice } from '../features/tasks/TaskControls'
import { getTaskStatus, TASK_STATUSES } from '../lib/status'
import { listParams, patchParams, positiveInt, UUID } from '../lib/listParams'

/** 服务端分页固定页大小。 */
const PAGE_SIZE = 20

/**
 * 任务列表页。
 *
 * 支持按状态筛选和分页。详情、取消与失败重试共用一个右侧抽屉，
 * `?task=` 用于从总览直接定位最近失败的任务。
 */
export function TasksPage() {
  const [searchParams, setSearchParams] = useListNavigation()
  const page = positiveInt(searchParams.get('page')) ?? 1
  const status = searchParams.get('status') ?? undefined
  const nodeId = searchParams.get('nodeId') || undefined
  const valid = !nodeId || UUID.test(nodeId)
  const tasks = useTasks({ page, pageSize: PAGE_SIZE, status, nodeId }, valid)
  // 行操作只属于打开时的列表。回退时立即丢弃，前进到同一筛选也不能重新激活旧的确认。
  const scope = searchParams.toString()
  const [selected, setSelected] = useScopedSelection<{ id: number; retry: boolean }>(scope)
  const [dispatchedId, setDispatchedId] = useState<number | null>(null)
  const taskId = selected?.id ?? positiveInt(searchParams.get('task')) ?? 0
  const onPage = tasks.isError ? undefined : tasks.data?.items.find((item) => item.id === taskId)

  /** 列表与重新派发后的跟踪链接共用入口。 */
  function openTask(id: number, retry = false) {
    setSelected({ id, retry })
    setDispatchedId(null)
  }

  /** 只清除任务定位参数，保持节点、状态和页码。重试成功后仍可按编号跟踪已移出列表的任务。 */
  function closeDialog(dispatched?: number) {
    setSelected()
    if (dispatched) setDispatchedId(dispatched)
    if (searchParams.has('task')) {
      // 关闭后退回总览时，不应再经过刚关闭的抽屉。
      setSearchParams(patchParams(searchParams, { task: null }), { replace: true })
    }
  }

  const updateParam = (key: string, value: string | null) =>
    setSearchParams(listParams(searchParams, key, value))

  return (
    <div className="space-y-4 xl:space-y-5">
      <PageHeader
        title="任务管理"
        description="跟踪任务进度，查看执行详情与失败原因"
        actions={
          valid && <RefreshButton busy={tasks.isFetching} onClick={() => void tasks.refetch()} />
        }
      />

      {dispatchedId !== null && <TaskDispatchNotice id={dispatchedId} onOpen={openTask} />}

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
            <TaskTable
              rows={tasks.data?.items ?? []}
              filtered={!!(status || nodeId)}
              onOpen={openTask}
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
