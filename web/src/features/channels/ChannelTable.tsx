import { useState } from 'react'
import { Link } from 'react-router-dom'
import type { ChannelView } from '../../api/types'
import { DataTable, TableTime, type DataTableColumn } from '../../components/data/DataTable'
import { StatusBadge } from '../../components/data/StatusBadge'
import { Button } from '../../components/ui/Button'
import { Icon } from '../../components/ui/Icon'
import type { Editor } from './configuration'
import { PauseChannelDialog } from './PauseChannelDialog'
import { useResumeChannel } from './queries'
import { scheduleSummary } from './schedule'

/** 渠道列；适配器与写入模式用等宽字体，便于运营核对配置。 */
const columns: Array<DataTableColumn<ChannelView>> = [
  {
    key: 'name',
    header: '渠道',
    slot: 'title',
    render: (channel) => (
      <Link
        to={`/channels/${channel.id}`}
        className="table-name block hover:text-primary sm:max-w-36 sm:truncate"
        title={channel.channelName}
      >
        {channel.channelName}
        <span className="table-meta">#{channel.id}</span>
      </Link>
    ),
  },
  {
    key: 'status',
    header: '状态',
    slot: 'status',
    render: (channel) => <StatusBadge kind="channel" status={channel.status} />,
  },
  {
    key: 'adapters',
    header: '适配器（列表 / 详情）',
    render: (channel) => (
      <div className="min-w-0 font-mono text-xs leading-5 sm:max-w-44">
        <div className="truncate" title={channel.sourceAdapter}>
          {channel.sourceAdapter}
        </div>
        <div className="truncate text-muted-foreground" title={channel.detailAdapter}>
          {channel.detailAdapter}
        </div>
      </div>
    ),
  },
  {
    key: 'write',
    header: '写入 / 保留',
    render: (channel) => (
      <div className="flex items-baseline gap-2 sm:block">
        <span className="font-mono text-xs">{channel.writeMode}</span>
        <span className="table-meta">
          {channel.retentionDays === null ? '永久' : `${channel.retentionDays} 天`}
        </span>
      </div>
    ),
  },
  {
    key: 'schedule',
    header: '调度',
    render: (channel) => (
      <span title={channel.scheduleJson}>{scheduleSummary(channel.scheduleJson)}</span>
    ),
  },
  {
    key: 'updated',
    header: '更新时间',
    slot: 'time',
    render: (channel) => <TableTime value={channel.updateTime} />,
  },
]

/** 页码和筛选由页面维护，操作目标只在当前结果范围内有效。 */
interface Props {
  /** 当前展示的行，可能来自上一次成功查询。 */
  rows: ChannelView[]
  /** 区分筛选无匹配与尚未配置渠道。 */
  filtered: boolean
  /** 同筛选翻页时仍展示上一页，但不得修改占位行。 */
  placeholder: boolean
  /** 表单由页面托管，重读列表失败时仍能保留编辑中的值。 */
  onEdit: (editor: Editor) => void
}

/** 暂停必须确认，恢复立即提交，错误只显示在发起请求的列表中。 */
export function ChannelTable({ rows, filtered, placeholder, onEdit }: Props) {
  const resume = useResumeChannel()
  const [pauseTarget, setPauseTarget] = useState<ChannelView | null>(null)
  const locked = placeholder || resume.isPending
  const actions: DataTableColumn<ChannelView> = {
    key: 'actions',
    header: '操作',
    slot: 'actions',
    render: (channel) => (
      <div className="flex flex-wrap items-center justify-end gap-1">
        {channel.status === 'active' ? (
          <Button
            size="sm"
            variant="outline"
            disabled={locked}
            onClick={() => {
              resume.reset()
              setPauseTarget(channel)
            }}
          >
            <Icon name="pause" />
            暂停
          </Button>
        ) : channel.status === 'paused' ? (
          <Button
            size="sm"
            variant="secondary"
            disabled={locked}
            onClick={() => resume.mutate(channel.id)}
          >
            <Icon name="play" />
            恢复
          </Button>
        ) : null}
        {channel.status !== 'retired' && (
          <Button
            size="sm"
            variant="ghost"
            disabled={locked}
            onClick={() => onEdit({ kind: 'channel', item: channel })}
          >
            编辑
          </Button>
        )}
        <Button
          size="sm"
          variant="ghost"
          disabled={locked}
          className="text-destructive"
          onClick={() => onEdit({ kind: 'channel', item: channel, remove: true })}
        >
          删除
        </Button>
      </div>
    ),
  }
  return (
    <>
      {resume.error && (
        <p role="alert" className="px-5 pb-3 text-sm text-destructive">
          {resume.error.message}
        </p>
      )}

      <DataTable
        columns={[...columns, actions]}
        rows={rows}
        rowKey={(channel) => channel.id}
        emptyTitle={filtered ? '没有符合条件的渠道' : '暂无渠道'}
        emptyDescription={
          filtered ? '试试其他分类或状态' : '配置数据渠道后，可在此查看调度并管理启停'
        }
        ariaLabel="渠道列表"
      />

      {pauseTarget && (
        <PauseChannelDialog channel={pauseTarget} onClose={() => setPauseTarget(null)} />
      )}
    </>
  )
}
