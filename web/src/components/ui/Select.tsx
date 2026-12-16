import type { SelectHTMLAttributes } from 'react'

/** 在表单中保留原生选择器和可访问名称，窄屏下长选项不撑开父级。 */
export function Select({
  label,
  ...props
}: SelectHTMLAttributes<HTMLSelectElement> & { label: string }) {
  return (
    <label className="block min-w-0 space-y-1.5 text-sm font-medium">
      <span>{label}</span>
      <select className="block w-full appearance-auto pr-3" {...props} />
    </label>
  )
}
