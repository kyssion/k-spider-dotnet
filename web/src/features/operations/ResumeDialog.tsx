import { Button } from '../../components/ui/Button'
import { Dialog } from '../../components/ui/Dialog'
import { useResumeOperation, type ResumeTarget } from './queries'

/** 恢复结果未知时关闭后重新核对。作业即使编号不变，也可能已在另一个游标暂停。 */
export function ResumeDialog({
  target,
  onClose,
}: {
  target: ResumeTarget | null
  onClose: () => void
}) {
  const review = target && 'host' in target
  const resume = useResumeOperation()
  // 写请求已发出时等待原回执，不能让重读的变化遮蔽服务端返回的错误。
  const message = resume.error?.message ?? (!target && !resume.isPending && '作业已变化或无法读取')
  return (
    <Dialog
      open
      title={review ? '解除主机等待' : '恢复重放'}
      busy={resume.isPending}
      onClose={onClose}
      footer={
        <Button
          disabled={!target || resume.isError}
          loading={resume.isPending}
          onClick={() => target && resume.mutate(target, { onSuccess: onClose })}
        >
          {review ? '已核对，确认解除' : '确认恢复'}
        </Button>
      }
    >
      {target &&
        (review ? (
          <p className="break-all">
            确认 {target.host} 的原请求已结束，且来源要求的等待时间已过。无法确认时请关闭。
          </p>
        ) : (
          <p>
            请先排除存储故障。作业 #{target.id} 将从详情 #{target.nextId} 继续。
          </p>
        ))}
      {message && <p role="alert">{message}。请关闭后重新核对。</p>}
    </Dialog>
  )
}
