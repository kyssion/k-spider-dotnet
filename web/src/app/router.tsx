import { createBrowserRouter } from 'react-router-dom'
import { ConsoleLayout } from './ConsoleLayout'
import { OverviewPage } from '../pages/OverviewPage'
import { ChannelsPage } from '../pages/ChannelsPage'
import { ChannelDetailPage } from '../pages/ChannelDetailPage'
import { TasksPage } from '../pages/TasksPage'
import { NodesPage } from '../pages/NodesPage'
import { NotFoundPage } from '../pages/NotFoundPage'

/**
 * 应用路由表。
 *
 * 用户系统已按 ADR 0014 暂缓移除：全部页面匿名可访问，无登录/账号路由与守卫；
 * 未来用户系统回归时按 auth.md 重建。
 */
export const router = createBrowserRouter([
  {
    element: <ConsoleLayout />,
    children: [
      { index: true, element: <OverviewPage /> },
      { path: 'channels', element: <ChannelsPage /> },
      { path: 'channels/:id', element: <ChannelDetailPage /> },
      { path: 'tasks', element: <TasksPage /> },
      { path: 'nodes', element: <NodesPage /> },
    ],
  },
  { path: '*', element: <NotFoundPage /> },
])
