import type { ReactNode } from 'react'
import { cn } from '../../lib/cn'

/** 本地图标名；不引入图标库，避免额外运行时依赖。 */
export type IconName =
  | 'activity'
  | 'alert'
  | 'arrow-left'
  | 'arrow-right'
  | 'chart'
  | 'chevron-down'
  | 'chevron-left'
  | 'chevron-right'
  | 'clock'
  | 'code'
  | 'folder'
  | 'globe'
  | 'grid'
  | 'inbox'
  | 'layers'
  | 'list'
  | 'loader'
  | 'menu'
  | 'monitor'
  | 'moon'
  | 'network'
  | 'panel'
  | 'pause'
  | 'play'
  | 'refresh'
  | 'server'
  | 'sun'
  | 'x'

/** 单一路径只保留几何数据，避免初始化整套 JSX。独立形状与特殊描边仍用原生元素。 */
const PATHS: Record<IconName, ReactNode> = {
  activity: 'M22 12h-4l-3 9L9 3l-3 9H2',
  alert:
    'm21.73 18-8-14a2 2 0 0 0-3.48 0l-8 14A2 2 0 0 0 4 21h16a2 2 0 0 0 1.73-3M12 9v4M12 17h.01',
  'arrow-left': 'm12 19-7-7 7-7M19 12H5',
  'arrow-right': 'M4 12h16m-7-7 7 7-7 7',
  chart: 'M10 3a9.2 9.2 0 1 0 11 11H10V3Zm4-1v8h8a9.5 9.5 0 0 0-8-8Z',
  'chevron-down': 'm6 9 6 6 6-6',
  'chevron-left': 'm15 18-6-6 6-6',
  'chevron-right': 'm9 18 6-6-6-6',
  clock: (
    <>
      <circle cx="12" cy="12" r="9.5" />
      <path d="M12 6v6l4 2" />
    </>
  ),
  code: 'm7 7-5 5 5 5m10-10 5 5-5 5m-3-14-4 18',
  folder: 'M2 18V6a2 2 0 0 1 2-2h5l3 3h8a2 2 0 0 1 2 2v9a2 2 0 0 1-2 2H4a2 2 0 0 1-2-2Zm0-8h20',
  globe: (
    <>
      <circle cx="12" cy="12" r="9.5" />
      <ellipse cx="12" cy="12" rx="4.25" ry="9.5" />
      <path d="M2.5 12h19" />
    </>
  ),
  grid: (
    <>
      <rect x="3" y="3" width="7" height="7" rx="1.5" />
      <rect x="14" y="3" width="7" height="7" rx="1.5" />
      <rect x="3" y="14" width="7" height="7" rx="1.5" />
      <rect x="14" y="14" width="7" height="7" rx="1.5" />
    </>
  ),
  inbox:
    'M22 12h-6l-2 3h-4l-2-3H2M5.45 5.11 2 12v6a2 2 0 0 0 2 2h16a2 2 0 0 0 2-2v-6l-3.45-6.89A2 2 0 0 0 16.76 4H7.24a2 2 0 0 0-1.79 1.11Z',
  layers: 'm12 2 10 5-10 5L2 7l10-5Zm-10 10 10 5 10-5M2 17l10 5 10-5',
  list: (
    <>
      <rect x="3" y="2.5" width="18" height="19" rx="3" />
      <path d="M7.5 7.5H8m3.5 0h5M7.5 12H8m3.5 0h5m-9 4.5H8m3.5 0H15" />
    </>
  ),
  loader: 'M21 12a9 9 0 1 1-6.219-8.56',
  menu: 'M4 6h16M4 12h16M4 18h16',
  monitor: (
    <>
      <rect x="2" y="3" width="20" height="14" rx="2" />
      <path d="M8 21h8M12 17v4" />
    </>
  ),
  moon: 'M12 3a6 6 0 0 0 9 9 9 9 0 1 1-9-9Z',
  network: (
    <>
      <rect x="9" y="2" width="6" height="6" rx="1" />
      <rect x="2" y="16" width="6" height="6" rx="1" />
      <rect x="16" y="16" width="6" height="6" rx="1" />
      <path d="M12 8v4m-7 4v-4h14v4" />
    </>
  ),
  panel: (
    <>
      <rect x="2" y="3" width="20" height="18" rx="2.5" />
      <path d="M9 3v18" />
    </>
  ),
  pause: <path d="M8 5v14m8-14v14" strokeWidth="3" />,
  play: 'M6 4v16l13-8L6 4Z',
  refresh: 'M21 4v6h-6m6 0a9.2 9.2 0 0 0-16-4M3 20v-6h6m-6 0a9.2 9.2 0 0 0 16 4',
  server: (
    <>
      <rect x="2" y="2" width="20" height="8" rx="2" />
      <rect x="2" y="14" width="20" height="8" rx="2" />
      <path d="M6 6h.01M6 18h.01" />
    </>
  ),
  sun: (
    <>
      <circle cx="12" cy="12" r="4" />
      <path d="M12 2v2M12 20v2M4.93 4.93l1.41 1.41M17.66 17.66l1.41 1.41M2 12h2M20 12h2M6.34 17.66l-1.41 1.41M19.07 4.93l-1.41 1.41" />
    </>
  ),
  x: 'M18 6 6 18M6 6l12 12',
}

/** 图标属性；className 可覆盖尺寸/颜色。 */
export interface IconProps {
  name: IconName
  className?: string
}

/** 装饰性 SVG 图标；统一 aria-hidden，语义由外层文本/按钮提供。 */
export function Icon({ name, className }: IconProps) {
  const path = PATHS[name]
  return (
    <svg
      viewBox="0 0 24 24"
      fill="none"
      stroke="currentColor"
      strokeWidth="1.8"
      strokeLinecap="round"
      strokeLinejoin="round"
      aria-hidden="true"
      focusable="false"
      className={cn('h-4 w-4', className)}
    >
      {typeof path === 'string' ? <path d={path} /> : path}
    </svg>
  )
}
