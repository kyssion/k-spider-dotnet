import { lazy, Suspense } from 'react'
import { LoadingState } from '../components/feedback/LoadingState'
import { useRoutes } from 'react-router-dom'
import { ConsoleLayout } from './ConsoleLayout'
import { OverviewPage } from '../pages/OverviewPage'
import { AdapterCatalogPage } from '../pages/AdapterCatalogPage'
import { ChannelsPage } from '../pages/ChannelsPage'
import { ChannelDetailPage } from '../pages/ChannelDetailPage'
import { TasksPage } from '../pages/TasksPage'
import { NodesPage } from '../pages/NodesPage'
import { NotFoundPage } from '../pages/NotFoundPage'

/** 大载荷的解码、阅读与下载仅在打开浏览页时加载。 */
const RawDataPage = lazy(() => import('../pages/RawDataPage'))
const ArticlesPage = lazy(() => import('../pages/ArticlesPage'))
const OperationsPage = lazy(() => import('../pages/OperationsPage'))
const browser = (
  <Suspense fallback={<LoadingState />}>
    <RawDataPage />
  </Suspense>
)

/**
 * 应用路由表。
 *
 * 用户系统已按 ADR 0014 暂缓移除：全部页面匿名可访问，无登录/账号路由与守卫；
 * 未来用户系统回归时按 auth.md 重建。
 */
export function AppRoutes() {
  return useRoutes([
    {
      element: <ConsoleLayout />,
      children: [
        { index: true, element: <OverviewPage /> },
        { path: 'adapters', element: <AdapterCatalogPage /> },
        { path: 'channels', element: <ChannelsPage /> },
        { path: 'channels/:id', element: <ChannelDetailPage /> },
        { path: 'raw-data', element: browser },
        { path: 'raw-data/sources/:id', element: browser },
        {
          path: 'articles',
          element: (
            <Suspense fallback={<LoadingState />}>
              <ArticlesPage />
            </Suspense>
          ),
        },
        {
          path: 'operations',
          element: (
            <Suspense fallback={<LoadingState />}>
              <OperationsPage />
            </Suspense>
          ),
        },
        { path: 'tasks', element: <TasksPage /> },
        { path: 'nodes', element: <NodesPage /> },
      ],
    },
    { path: '*', element: <NotFoundPage /> },
  ])
}
