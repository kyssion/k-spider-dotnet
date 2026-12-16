import { render, screen } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { MemoryRouter } from 'react-router-dom'
import { describe, expect, it } from 'vitest'
import { TaskDistribution } from './TaskDistribution'

describe('TaskDistribution', () => {
  it('无快照与零任务可区分，空库仍能按状态跳转', () => {
    const { rerender } = render(<TaskDistribution />, { wrapper: MemoryRouter })
    const running = screen.getByRole('link', { name: /运行中/ })
    expect(running).toHaveTextContent('运行中—')
    rerender(<TaskDistribution tasks={{ total: 0, byStatus: {} }} />)
    expect(running).toHaveTextContent('运行中0')
    expect(running).toHaveAttribute('href', '/tasks?status=running')
  })

  it('悬停图例显示对应计数，移开后还原总数', async () => {
    const user = userEvent.setup()
    render(<TaskDistribution tasks={{ total: 1234, byStatus: { success: 1200, running: 34 } }} />, {
      wrapper: MemoryRouter,
    })
    expect(screen.getByText('1,234')).toBeInTheDocument()
    const running = screen.getByRole('link', { name: /运行中/ })
    expect(running).toHaveTextContent('运行中34')
    await user.hover(running)
    expect(screen.queryByText('1,234')).not.toBeInTheDocument()
    expect(screen.getAllByText('34')).toHaveLength(2)
    await user.unhover(running)
    expect(screen.getByText('1,234')).toBeInTheDocument()
  })

  it('键盘聚焦切换圆心计数，大数缩写时图例仍保留精确值', async () => {
    const user = userEvent.setup()
    render(
      <TaskDistribution tasks={{ total: 123456, byStatus: { pushing: 23, success: 123433 } }} />,
      { wrapper: MemoryRouter },
    )
    expect(screen.getByText('12.3万')).toBeInTheDocument()
    expect(screen.getByRole('link', { name: /成功/ })).toHaveTextContent('123,433')
    await user.tab()
    await user.tab()
    expect(screen.getByRole('link', { name: /推送中/ })).toHaveFocus()
    expect(screen.getAllByText('23')).toHaveLength(2)
    await user.tab({ shift: true })
    expect(screen.getByText('12.3万')).toBeInTheDocument()
  })
})
