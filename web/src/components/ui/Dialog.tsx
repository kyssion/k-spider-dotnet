import { useEffect, useLayoutEffect, useRef, type ReactNode } from 'react'
import { cn } from '../../lib/cn'
import { Button } from './Button'
import { Icon } from './Icon'

/** 受控弹层；确认操作居中，导航和详情从两侧打开，正文独立滚动。 */
export interface DialogProps {
  open: boolean
  title: string
  onClose: () => void
  children: ReactNode
  footer?: ReactNode
  placement?: 'center' | 'left' | 'right'
  /** 写请求未完成时锁住所有关闭入口，防止错误信息丢失或重复操作。 */
  busy?: boolean
}

/** 使用原生模态层管理焦点，避免把键盘操作送到遮罩后的写操作按钮。 */
export function Dialog({
  open,
  title,
  onClose,
  children,
  footer,
  placement = 'center',
  busy = false,
}: DialogProps) {
  const ref = useRef<HTMLDialogElement>(null)

  // 仅开关切换时重建焦点范围；内容刷新或请求报错不应让焦点跳回标题栏。
  useLayoutEffect(() => {
    const element = ref.current
    if (!open || !element) return
    // React 可能先移除 <dialog> 再执行清理，此时原生 close 无法自行恢复焦点。
    const trigger = document.activeElement
    if (element.showModal) {
      element.showModal()
    } else {
      element.open = true
    }
    return () => {
      element.close?.()
      if (trigger instanceof HTMLElement && trigger.isConnected) {
        trigger.focus({ preventScroll: true })
      }
    }
  }, [open])

  useEffect(() => {
    if (!open || busy) return
    const escape = (event: KeyboardEvent) => {
      if (event.key === 'Escape') {
        event.preventDefault()
        onClose()
      }
    }
    document.addEventListener('keydown', escape)
    return () => document.removeEventListener('keydown', escape)
  }, [open, onClose, busy])

  if (!open) return null
  return (
    <dialog
      ref={ref}
      data-placement={placement}
      aria-label={title}
      aria-modal="true"
      onCancel={(event) => {
        event.preventDefault()
        if (!busy) onClose()
      }}
      onMouseDown={(event) => {
        if (event.target !== event.currentTarget) return
        event.preventDefault()
        if (!busy) onClose()
      }}
      className={cn(
        'fixed inset-0 w-full max-w-lg border bg-card text-card-foreground dialog-shadow',
        placement === 'center'
          ? 'm-auto max-h-[90dvh] w-[calc(100%-2rem)] rounded-lg'
          : 'h-dvh max-h-dvh',
        placement === 'left' && 'mr-auto w-72 max-w-[85vw]',
        placement === 'right' && 'ml-auto',
      )}
    >
      <div className="flex h-full max-h-[inherit] flex-col">
        <div className="flex items-center justify-between gap-3 border-b px-5 py-3">
          <h2 className="text-base font-semibold break-all">{title}</h2>
          <Button variant="ghost" size="icon" aria-label="关闭" disabled={busy} onClick={onClose}>
            <Icon name="x" className="size-5" />
          </Button>
        </div>
        <div className="overflow-auto p-5 text-sm leading-6">{children}</div>
        {footer ? (
          <div className="mt-auto flex flex-wrap justify-end gap-2 border-t bg-muted/50 px-5 py-4">
            {footer}
          </div>
        ) : null}
      </div>
    </dialog>
  )
}
