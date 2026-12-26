import { useId, type InputHTMLAttributes } from 'react'
import { cn } from '../../lib/cn'

/** 输入框属性；label/error/hint 会自动关联 aria-describedby。 */
export interface InputProps extends InputHTMLAttributes<HTMLInputElement> {
  label?: string
  error?: string
  hint?: string
}

/**
 * 表单输入框。
 *
 * 错误优先于 hint，保证同一时刻只读到一个描述；id 缺省时用 useId 生成，
 * 避免多个表单实例的 label 关联冲突。
 */
export function Input({ id, label, error, hint, className, ...props }: InputProps) {
  const generatedId = useId()
  const inputId = id ?? generatedId
  const descriptionId = error || hint ? `${inputId}-description` : undefined

  return (
    <div className="space-y-1.5">
      {label ? (
        <label htmlFor={inputId} className="text-sm font-medium text-foreground">
          {label}
        </label>
      ) : null}
      <input
        id={inputId}
        aria-invalid={error ? true : undefined}
        aria-describedby={descriptionId}
        className={cn(
          'flex h-9 w-full rounded-md border bg-background px-3 py-1 text-sm control-shadow input-focus transition-colors',
          'placeholder:text-muted-foreground',
          'disabled:cursor-not-allowed disabled:opacity-50',
          error ? 'border-destructive' : 'border-input',
          className,
        )}
        {...props}
      />
      {error ? (
        <p id={descriptionId} className="text-xs text-destructive">
          {error}
        </p>
      ) : hint ? (
        <p id={descriptionId} className="text-xs text-muted-foreground">
          {hint}
        </p>
      ) : null}
    </div>
  )
}
