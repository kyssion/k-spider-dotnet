import { useEffect } from 'react'
import { useLocation, useNavigate } from 'react-router-dom'
import { useListParams, useScopedSelection } from '../../lib/useListParams'
import { patchParams } from '../../lib/listParams'

/** 确认只属于打开时的历史位置。切换后立即丢弃，前进回原地址也要重新核对。 */
export function useRecoveryTarget<T>() {
  return useScopedSelection<T>(useLocation())
}

/** 等待对应区域挂载后再移动焦点。渠道诊断需将表头滚动到视口起点。 */
export function useSectionFocus(id: 'jobs' | 'diagnostics') {
  const location = useLocation()
  useEffect(() => {
    if (location.hash !== '#' + id) return
    const section = document.getElementById(id)
    section?.focus({ preventScroll: id === 'diagnostics' })
    if (id === 'diagnostics') section?.scrollIntoView?.({ block: 'start' })
  }, [id, location])
}

/** 渠道筛选及锚点都跟随历史记录，快照刷新不会改写地址或重新抢焦点。 */
export function useDiagnosticNavigation() {
  const params = useListParams()
  const navigate = useNavigate()
  useSectionFocus('diagnostics')
  const name = params.get('channel') ?? ''
  const scope = params.get('scope') ?? ''
  /** 只替换渠道筛选，清空条件或切换范围时回到第一页。 */
  function apply(channel: string, scope: string, page = 1) {
    const next = patchParams(params, { channel, scope, channelPage: page > 1 ? page : undefined })
    navigate('?' + next + '#diagnostics')
  }
  return { params, name, scope, apply }
}
