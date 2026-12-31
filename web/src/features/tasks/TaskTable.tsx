import type { TaskView } from '../../api/types'
import { DataTable, type DataTableColumn } from '../../components/data/DataTable'
import { statusColumn, updatedColumn } from '../../components/data/recordColumns'
import { truncate } from '../../lib/format'
import { TaskRowActions, type OpenTask } from './TaskControls'
import { failureInfo } from './taskActions'

/** 展示列无需持有页面状态，任务包只截断预览，完整字段留给抽屉。 */
const columns: DataTableColumn<TaskView>[] = [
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
  statusColumn('task'),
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
  updatedColumn(),
]

/** 任务表只接收当前范围内的行，不保留上一次查询的操作入口。 */
interface Props {
  rows: TaskView[]
  /** 区分尚无任务与筛选无结果。 */
  filtered: boolean
  /** 选中项的生命周期由页面管理。 */
  onOpen: OpenTask
}

/** 仅操作列依赖当前列表的打开方式，窄屏与桌面共用同一组按钮。 */
export function TaskTable({ rows, filtered, onOpen }: Props) {
  const actions: DataTableColumn<TaskView> = {
    key: 'actions',
    header: '操作',
    slot: 'actions',
    render: (task) => <TaskRowActions task={task} onOpen={onOpen} />,
  }
  return (
    <DataTable
      columns={[...columns, actions]}
      rows={rows}
      rowKey={(task) => task.id}
      emptyTitle={filtered ? '没有符合条件的任务' : '暂无任务'}
      emptyDescription={
        filtered ? '请核对节点编号或切换状态' : '渠道开始调度后，任务记录会显示在这里'
      }
      ariaLabel="任务列表"
    />
  )
}
