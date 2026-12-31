import { act, renderHook } from '@testing-library/react'
import type { ReactNode } from 'react'
import { MemoryRouter, useLocation, useNavigate } from 'react-router-dom'
import { expect, it } from 'vitest'
import { patchParams } from './listParams'
import { useListNavigation, useScopedSelection } from './useListParams'

it('刷新同一列表保留行选择，跨范围后立即清除，前进也不恢复', () => {
  const { result, rerender } = renderHook((scope) => useScopedSelection<number>(scope), {
    initialProps: 'page=1',
  })
  act(() => result.current[1](8))
  rerender('page=1')
  expect(result.current[0]).toBe(8)
  rerender('page=2')
  expect(result.current[0]).toBeUndefined()
  rerender('page=1')
  expect(result.current[0]).toBeUndefined()
})

it('范围切换与目标失效同轮发生时直接关闭，不能把失效提示带到新范围', () => {
  const { result, rerender } = renderHook(
    ({ scope, exists }) => {
      const [selected, select] = useScopedSelection<number | null>(scope)
      if (selected && !exists) select(null)
      return { selected, select }
    },
    { initialProps: { scope: 'id=8', exists: true } },
  )
  act(() => result.current.select(8))
  expect(result.current.selected).toBe(8)
  rerender({ scope: '', exists: false })
  expect(result.current.selected).toBeUndefined()
})

it('替换页码保留多值条件与阅读位置，回退直接回到原筛选', () => {
  const wrapper = ({ children }: { children: ReactNode }) => (
    <MemoryRouter initialEntries={['/articles', '/articles?q=产业&tag=a&tag=b']}>
      {children}
    </MemoryRouter>
  )
  const { result } = renderHook(
    () => {
      const [params, setParams] = useListNavigation()
      const location = useLocation()
      return { params, setParams, location, navigate: useNavigate() }
    },
    { wrapper },
  )
  const { params, setParams, location } = result.current
  const state = { reading: location.key }
  act(() => {
    setParams(patchParams(params, { page: 2 }), { replace: true, state })
  })
  expect(params.has('page')).toBe(false)
  expect(result.current.params.getAll('tag')).toEqual(['a', 'b'])
  expect(result.current.params.get('page')).toBe('2')
  expect(result.current.location.state).toEqual(state)
  act(() => {
    void result.current.navigate(-1)
  })
  expect(result.current.location.search).toBe('')
})
