import { Outlet } from 'react-router-dom'
import { AppShell } from '../components/layout/AppShell'

/**
 * 控制台布局：AppShell + 子路由。
 *
 * 用户系统已按 ADR 0014 暂缓移除：无登录态检查，直接渲染外壳与页面。
 */
export function ConsoleLayout() {
  return (
    <AppShell>
      <Outlet />
    </AppShell>
  )
}
