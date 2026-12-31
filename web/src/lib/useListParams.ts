import { useMemo, useState } from 'react'
import { useLocation, useNavigate, type Location, type NavigateOptions } from 'react-router-dom'

/** 只读当前查询串，不合并隐式默认值。修改前由 patchParams 复制。
 * @returns 保留重复键与原有顺序的查询快照。
 */
export function useListParams() {
  const { search } = useLocation()
  return useMemo(() => new URLSearchParams(search), [search])
}

/** 列表只提交已构造好的完整参数。路由负责历史条目、替换方式与连续阅读的位置。
 * @returns 当前筛选快照与整组参数的提交入口。
 */
export function useListNavigation() {
  const params = useListParams()
  const navigate = useNavigate()
  const setParams = (next: URLSearchParams, options?: NavigateOptions) =>
    navigate('?' + next, options)
  return [params, setParams] as const
}

/**
 * 切换范围时立即丢弃选择，前进回原地址也不能复活旧确认。刷新数据不改变范围。
 * @param scope 普通列表按筛选字符串绑定，恢复操作按完整历史位置绑定。
 * @returns 当前对象与选择入口，省略对象可关闭窗口。
 */
export function useScopedSelection<T>(scope: string | Location) {
  const [selection, setSelection] = useState<{ target: T; scope: typeof scope }>()
  // 导航优先于轮询失效。清理状态的这一轮也不能交出旧目标，否则调用方可能把它写回新位置。
  const expired = selection && selection.scope !== scope
  if (expired) setSelection(undefined)
  const select = (target?: T) => setSelection(target === undefined ? undefined : { target, scope })
  return [expired ? undefined : selection?.target, select] as const
}
