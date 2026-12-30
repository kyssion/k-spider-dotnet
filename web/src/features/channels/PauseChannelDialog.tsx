import { isConflict } from '../../api/errors'
import type { ChannelView } from '../../api/types'
import { Button } from '../../components/ui/Button'
import { Dialog } from '../../components/ui/Dialog'
import { Icon } from '../../components/ui/Icon'
import { usePauseChannel } from './queries'

/** 仅在选中渠道时挂载，避免下次确认误用上一次的错误或请求状态。 */
interface PauseChannelDialogProps {
  channel: Pick<ChannelView, 'id' | 'channelName'>
  onClose: () => void
}

/** 列表与详情共用确认边界；写入及重新查询期间不允许重复提交。 */
export function PauseChannelDialog({ channel, onClose }: PauseChannelDialogProps) {
  const pause = usePauseChannel()
  // 保留原渠道名和冲突原因供核对，不在旧窗口里对刷新后的渠道再次提交。
  const conflict = isConflict(pause.error)

  return (
    <Dialog
      open
      title={`暂停渠道「${channel.channelName}」`}
      onClose={onClose}
      busy={pause.isPending}
      footer={
        <>
          <Button variant="outline" disabled={pause.isPending} onClick={onClose}>
            {conflict ? '关闭' : '取消'}
          </Button>
          {!conflict && (
            <Button
              variant="danger"
              loading={pause.isPending}
              onClick={() => pause.mutate(channel.id, { onSuccess: onClose })}
            >
              确认暂停
            </Button>
          )}
        </>
      }
    >
      <div className="flex items-start gap-3">
        <span className="grid size-10 shrink-0 place-items-center rounded-full bg-warning/10 text-warning">
          <Icon name="pause" className="size-5" />
        </span>
        <div>
          <p>暂停后，该渠道将不再接收新任务。</p>
          <p className="text-muted-foreground">正在运行的任务会继续执行。</p>
          {pause.error && (
            <p role="alert" className="mt-2 text-destructive">
              {pause.error.message}
            </p>
          )}
        </div>
      </div>
    </Dialog>
  )
}
