import { Link } from 'react-router-dom'
import { Icon } from '../ui/Icon'
import { Button } from '../ui/Button'

/** 错误态属性；onRetry 为空时不展示重试按钮。 */
export interface ErrorStateProps {
  title?: string
  message?: string
  onRetry?: () => void
}

/** 非法地址没有可安全重试的请求，只有用户主动重置后才能解除筛选。 */
export function InvalidFilters({ to }: { to: string }) {
  return (
    <p role="alert" className="p-4 text-center">
      筛选条件无效，请检查地址或{' '}
      <Link className="panel-link" to={to}>
        重置筛选
      </Link>
    </p>
  )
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
