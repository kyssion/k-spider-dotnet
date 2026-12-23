import { useEffect, useState, type ReactNode } from 'react'
import { Link, NavLink, useLocation } from 'react-router-dom'
import { cn } from '../../lib/cn'
import { themeLabel } from '../../lib/theme'
import { usePreferences } from '../../stores/preferences'
import { Button } from '../ui/Button'
import { Dialog } from '../ui/Dialog'
import { Icon, type IconName } from '../ui/Icon'

/** 侧栏、横排和抽屉共用同一组路由与图标；渠道详情沿用渠道高亮。 */
const NAV_ITEMS: Array<{ to: string; label: string; icon: IconName }> = [
  { to: '/', label: '总览', icon: 'grid' },
  { to: '/channels', label: '渠道', icon: 'layers' },
  { to: '/adapters', label: '适配器', icon: 'code' },
  { to: '/raw-data', label: '数据浏览', icon: 'inbox' },
  { to: '/articles', label: '文章', icon: 'panel' },
  { to: '/operations', label: '运行保障', icon: 'activity' },
  { to: '/tasks', label: '任务', icon: 'list' },
  { to: '/nodes', label: '节点', icon: 'server' },
]

/** 布局只管理本地偏好和导航，无需业务数据。 */
export interface AppShellProps {
  children: ReactNode
}

/** 统一品牌入口；折叠时保留图形和可访问名称。 */
function Brand({ compact = false }: { compact?: boolean }) {
  return (
    <Link to="/" aria-label="KSpider 控制台" className="inline-flex items-center gap-2.5">
      <img src="/kspider.svg" alt="" width="34" height="34" />
      {!compact && <span className="text-[21px] font-bold tracking-tight">KSpider</span>}
    </Link>
  )
}

/** 横排导航在中等宽度下保留全部入口；折叠只影响桌面侧栏。 */
function Navigation({
  compact,
  horizontal,
  onNavigate,
}: {
  compact?: boolean
  horizontal?: boolean
  onNavigate?: () => void
}) {
  return (
    <nav
      aria-label="主导航"
      className={cn('flex', horizontal ? 'gap-1 whitespace-nowrap' : 'flex-col gap-1.5')}
    >
      {NAV_ITEMS.map(({ to, label, icon }) => (
        <NavLink
          key={to}
          to={to}
          end={to === '/'}
          title={compact ? label : undefined}
          aria-label={label}
          onClick={onNavigate}
          className={({ isActive }) =>
            cn(
              'flex items-center rounded-[8px] font-medium',
              horizontal ? 'h-9 gap-1 px-2 text-sm' : 'h-11 gap-3.5 px-4 text-[15px]',
              compact && 'justify-center px-0',
              isActive
                ? 'bg-secondary text-primary'
                : 'text-muted-foreground hover:bg-muted hover:text-foreground',
            )
          }
        >
          {!horizontal && <Icon name={icon} className="size-[19px]" />}
          {!compact && label}
        </NavLink>
      ))}
    </nav>
  )
}

/** 控制台外壳：桌面侧栏、平板顶栏和手机抽屉在同一处切换。 */
export function AppShell({ children }: AppShellProps) {
  const { sidebarCollapsed, toggleSidebar, theme, cycleTheme, timeZone, setTimeZone } =
    usePreferences()
  const { pathname } = useLocation()
  const [menuOpen, setMenuOpen] = useState(false)
  const section = `/${pathname.split('/')[1]}`
  const current = NAV_ITEMS.find(({ to }) => to === section)
  const isDetail = section === '/channels' && pathname.split('/')[2]
  const themeIcon = theme === 'dark' ? 'moon' : theme === 'light' ? 'sun' : 'monitor'

  // 从手机转到宽屏后立即释放原生模态层，防止抽屉继续拦截导航。
  useEffect(() => {
    if (!menuOpen) return
    const wide = window.matchMedia('(min-width: 48rem)')
    const close = () => setMenuOpen(false)
    wide.addEventListener('change', close)
    return () => wide.removeEventListener('change', close)
  }, [menuOpen])

  return (
    <div className="min-h-dvh lg:flex">
      <aside
        className={cn(
          'sticky top-0 hidden h-dvh shrink-0 flex-col overflow-y-auto border-r bg-sidebar lg:flex',
          sidebarCollapsed ? 'w-16' : 'w-52 xl:w-56',
        )}
      >
        <div
          className={cn(
            'flex h-16 shrink-0 items-center compact:h-14',
            sidebarCollapsed ? 'justify-center' : 'px-6',
          )}
        >
          <Brand compact={sidebarCollapsed} />
        </div>
        <div className={sidebarCollapsed ? 'px-2 py-6' : 'px-4 py-6'}>
          {!sidebarCollapsed && (
            <p className="mb-3 px-4 text-xs font-medium text-muted-foreground">工作空间</p>
          )}
          <Navigation compact={sidebarCollapsed} />
        </div>
        <div className="mt-auto">
          {!sidebarCollapsed && (
            <img src="/mesh.svg" alt="" className="w-full opacity-70 dark:opacity-50" />
          )}
          <div className="border-t p-3">
            <Button
              variant="ghost"
              className={cn(
                'w-full text-muted-foreground',
                !sidebarCollapsed && 'justify-start gap-3',
              )}
              onClick={toggleSidebar}
              title={sidebarCollapsed ? '展开侧栏' : '收起侧栏'}
              aria-label={sidebarCollapsed ? '展开侧栏' : '收起侧栏'}
            >
              <Icon name="panel" className="size-[18px] shrink-0" />
              {!sidebarCollapsed && '收起侧栏'}
            </Button>
          </div>
        </div>
      </aside>

      <div className="min-w-0 flex-1">
        <header className="flex h-16 items-center justify-between gap-2 border-b bg-sidebar px-4 sm:px-6 xl:px-8 compact:h-14">
          <div className="flex items-center gap-2 lg:hidden">
            <Button
              size="icon"
              variant="ghost"
              aria-label="打开导航"
              aria-expanded={menuOpen}
              onClick={() => setMenuOpen(true)}
              className="-ml-2 md:hidden"
            >
              <Icon name="menu" className="size-5" />
            </Button>
            <Brand compact />
          </div>
          <div className="hidden min-w-0 overflow-x-auto md:block lg:hidden">
            <Navigation horizontal />
          </div>
          <div className="hidden items-center gap-2.5 text-sm text-muted-foreground lg:flex">
            <Link className="hover:text-primary" to="/">
              控制台
            </Link>
            <Icon name="chevron-right" className="size-3.5" />
            {isDetail && (
              <>
                <Link className="hover:text-primary" to="/channels">
                  渠道
                </Link>
                <Icon name="chevron-right" className="size-3.5" />
              </>
            )}
            <span className="font-medium text-foreground">
              {isDetail ? '渠道详情' : current?.label}
            </span>
          </div>

          <div className="flex items-center gap-1 text-muted-foreground sm:gap-3">
            <div className="picker">
              <Icon name="globe" className="pointer-events-none absolute left-2.5 size-[17px]" />
              <select
                aria-label="展示时区"
                title={`展示时区：${timeZone}`}
                value={timeZone}
                onChange={(event) => setTimeZone(event.target.value)}
                className="w-9 border-0 bg-transparent px-0 text-[13px] text-transparent hover:bg-muted sm:w-auto sm:pr-9 sm:pl-9 sm:text-muted-foreground"
              >
                {['Asia/Shanghai', 'UTC', 'America/New_York'].map((zone) => (
                  <option className="bg-card text-foreground" key={zone}>
                    {zone}
                  </option>
                ))}
              </select>
              <Icon name="chevron-down" className="hidden sm:block" />
            </div>
            <div className="h-5 border-l" />
            <Button
              variant="ghost"
              size="sm"
              className="px-2"
              onClick={cycleTheme}
              title={`切换主题（当前：${themeLabel(theme)}）`}
              aria-label={`主题：${themeLabel(theme)}`}
            >
              <Icon name={themeIcon} className="size-[18px]" />
              <span className="hidden lg:inline">{themeLabel(theme)}</span>
            </Button>
          </div>
        </header>

        <main className="mx-auto w-full max-w-[1600px] p-4 sm:px-6 sm:py-5 xl:px-8 compact:py-3 roomy:py-7">
          {children}
        </main>
      </div>

      <Dialog open={menuOpen} placement="left" title="控制台" onClose={() => setMenuOpen(false)}>
        <Navigation onNavigate={() => setMenuOpen(false)} />
      </Dialog>
    </div>
  )
}
