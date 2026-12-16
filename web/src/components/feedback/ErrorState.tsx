import { Icon } from '../ui/Icon'
import { Button } from '../ui/Button'

/** 错误态属性；onRetry 为空时不展示重试按钮。 */
export interface ErrorStateProps {
  title?: string
  message?: string
  onRetry?: () => void
}

/** 统一错误态；不展示堆栈，只展示可操作信息。 */
export function ErrorState({ title = '加载失败', message, onRetry }: ErrorStateProps) {
  return (
    <div
      role="alert"
      className="flex flex-col items-center justify-center gap-3 px-5 py-10 text-center"
    >
      <span className="grid size-12 place-items-center rounded-full bg-destructive/10 text-destructive">
        <Icon name="alert" className="size-6" />
      </span>
      <p className="text-sm font-medium">{title}</p>
      {message ? (
        <p className="max-w-full text-[13px] break-words text-muted-foreground">{message}</p>
      ) : null}
      {onRetry ? (
        <Button variant="outline" size="sm" onClick={onRetry}>
          <Icon name="refresh" />
          重试
        </Button>
      ) : null}
    </div>
  )
}
