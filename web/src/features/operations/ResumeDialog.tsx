import { Button } from '../../components/ui/Button'
import { Dialog } from '../../components/ui/Dialog'
import { useResumeOperation, type ResumeTarget } from './queries'

/** 每次打开单独创建写请求状态。主机恢复结果未知时，必须关闭并核对新的等待信息。 */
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
          disabled={review && resume.isError}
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
      {resume.error && <p role="alert">{resume.error.message}</p>}
    </Dialog>
  )
}
