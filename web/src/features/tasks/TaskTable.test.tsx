import { render, screen, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { expect, it, vi } from 'vitest'
import { TASKS } from '../../../tests/fixtures/management'
import { TaskDispatchNotice } from './TaskControls'
import { TaskTable } from './TaskTable'

const failed = { ...TASKS.items[0], id: 17, status: 'run_failed' }

it('只预选可重派行的重试意图，详情与取消均需先核对任务', async () => {
  const user = userEvent.setup()
  const onOpen = vi.fn()
  const other = { ...failed, id: 18, taskType: 'other' }
  render(<TaskTable rows={[failed, other]} filtered onOpen={onOpen} />)
  const row = within(screen.getByRole('row', { name: /#17/ }))
  await user.click(row.getByRole('button', { name: '详情' }))
  await user.click(row.getByRole('button', { name: '取消' }))
  await user.click(row.getByRole('button', { name: '重新执行' }))
  const another = within(screen.getByRole('row', { name: /#18/ }))
  expect(another.queryByRole('button', { name: '重新执行' })).toBeNull()
  await user.click(another.getByRole('button', { name: '详情' }))
  expect(onOpen.mock.calls).toEqual([[17], [17], [17, true], [18]])
})

it('同一编号刷新到终态后撤下写入口，异常扩展字段不遮挡完整任务包', () => {
  const onOpen = vi.fn()
  const { rerender } = render(<TaskTable rows={[failed]} filtered onOpen={onOpen} />)
  const taskDetailJson = JSON.stringify({ note: '内容'.repeat(60) })
  const done = { ...failed, status: 'success', extraJson: '{', taskDetailJson }
  rerender(<TaskTable rows={[done]} filtered onOpen={onOpen} />)
  expect(screen.getByTitle(taskDetailJson).textContent).toBe(taskDetailJson.slice(0, 90) + '…')
  expect(screen.getByRole('cell', { name: '0' })).toBeVisible()
  expect(screen.getByRole('cell', { name: '成功' })).toBeVisible()
  expect(screen.queryByRole('button', { name: /取消|重新执行/ })).toBeNull()
  expect(screen.getByRole('button', { name: '详情' })).toBeEnabled()
})

it('无任务与筛选未命中给出不同的下一步', () => {
  const onOpen = vi.fn()
  const { rerender } = render(<TaskTable rows={[]} filtered={false} onOpen={onOpen} />)
  expect(screen.getByText('暂无任务')).toBeVisible()
  rerender(<TaskTable rows={[]} filtered onOpen={onOpen} />)
  expect(screen.getByText('没有符合条件的任务')).toBeVisible()
  expect(screen.getByText('请核对节点编号或切换状态')).toBeVisible()
})

it('重新派发的回执只跟踪原编号，不预选再次重试', async () => {
  const user = userEvent.setup()
  const onOpen = vi.fn()
  render(<TaskDispatchNotice id={17} onOpen={onOpen} />)
  const notice = screen.getByRole('status')
  expect(notice).toHaveTextContent('任务 #17 已重新派发，执行结果请查看任务状态。')
  await user.click(within(notice).getByRole('button', { name: '查看任务' }))
  expect(onOpen.mock.calls).toEqual([[17]])
})
