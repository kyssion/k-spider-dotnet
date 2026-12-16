import type { ReactNode } from 'react'

/** 空态属性；action 用于给用户下一步入口。 */
export interface EmptyStateProps {
  title: string
  description?: string
  action?: ReactNode
}

/** 统一空态，避免各页面出现不同的“无数据”表达。 */
export function EmptyState({ title, description, action }: EmptyStateProps) {
  return (
    <div className="flex flex-col items-center justify-center gap-1.5 px-6 py-6 text-center compact:py-4">
      <img src="/inbox.svg" alt="" width="92" height="60" className="compact:w-[72px]" />
      <p className="text-sm font-medium">{title}</p>
      {description ? (
        <p className="max-w-md text-[13px] text-muted-foreground">{description}</p>
      ) : null}
      {action}
    </div>
  )
}
