import type { ReactNode } from 'react'
import { cn } from '../../lib/cn'
import type { StatusTone } from '../../lib/status'

/** 状态徽标；tone 只表达语义，具体颜色由 TONES 统一维护。 */
export interface BadgeProps {
  tone?: StatusTone
  children: ReactNode
  className?: string
}

/** 语义色映射；状态文字与色点同时存在，不依赖颜色单独传达信息。 */
const TONES: Record<StatusTone, string> = {
  neutral: 'bg-muted text-muted-foreground',
  info: 'bg-info/10 text-info',
  success: 'bg-success/10 text-success',
  warning: 'bg-warning/10 text-warning',
  danger: 'bg-destructive/10 text-destructive',
  running: 'bg-primary/10 text-primary',
}

/** 轻量状态徽标。 */
export function Badge({ tone = 'neutral', children, className }: BadgeProps) {
  return (
    <span
      data-tone={tone}
      className={cn(
        'inline-flex items-center gap-1.5 rounded-md px-2 py-1 text-xs font-medium badge-edge',
        TONES[tone],
        className,
      )}
    >
      <span className="h-1.5 w-1.5 rounded-full bg-current" aria-hidden="true" />
      {children}
    </span>
  )
}
