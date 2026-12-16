import { Icon } from '../ui/Icon'

/** 加载态属性；label 用于区分页面级与局部加载。 */
export interface LoadingStateProps {
  label?: string
}

/** 统一加载态。 */
export function LoadingState({ label = '加载中…' }: LoadingStateProps) {
  return (
    <div
      className="flex min-h-40 items-center justify-center gap-2 px-4 py-8 text-sm text-muted-foreground"
      role="status"
    >
      <Icon name="loader" className="size-5 animate-spin text-primary" />
      <span>{label}</span>
    </div>
  )
}
