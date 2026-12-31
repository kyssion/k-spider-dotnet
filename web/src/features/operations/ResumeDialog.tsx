import { Button } from '../../components/ui/Button'
import { Dialog } from '../../components/ui/Dialog'
import { useResumeOperation, type ResumeTarget } from './queries'

/** 恢复结果未知时关闭后重新核对。作业即使编号不变，也可能已在另一个游标暂停。 */
export function ResumeDialog({ target, onClose }: { target: ResumeTarget; onClose: () => void }) {
  const review = 'host' in target
  const resume = useResumeOperation()
  return (
    <Dialog
      open
      title={review ? '解除主机等待' : '恢复重放'}
      busy={resume.isPending}
      onClose={onClose}
      footer={
        <Button
          disabled={resume.isError}
          loading={resume.isPending}
          onClick={() => resume.mutate(target, { onSuccess: onClose })}
        >
          {review ? '已核对，确认解除' : '确认恢复'}
        </Button>
      }
    >
      {review ? (
        <p className="break-all">
          确认 {target.host} 的原请求已结束，且来源要求的等待时间已过。无法确认时请关闭。
        </p>
      ) : (
        <p>
          请先排除存储故障。作业 #{target.id} 将从详情 #
          {Math.max(target.fromId ?? 1, target.lastId + 1)} 继续。
        </p>
      )}
      {resume.error && <p role="alert">{resume.error.message}。请关闭后重新核对。</p>}
    </Dialog>
  )
}
