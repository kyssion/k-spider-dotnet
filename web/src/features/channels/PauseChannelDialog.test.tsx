import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { render, screen, waitFor } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { afterEach, describe, expect, it, vi } from 'vitest'
import * as channels from '../../api/endpoints/channels'
import { PauseChannelDialog } from './PauseChannelDialog'

/** 只替换 API 边界，确认、失败和关闭均经过真实 mutation 生命周期。 */
function openDialog() {
  const pause = vi.spyOn(channels, 'pauseChannel').mockResolvedValue(undefined)
  const onClose = vi.fn()
  render(
    <QueryClientProvider client={new QueryClient()}>
      <PauseChannelDialog channel={{ id: 42, channelName: '快讯' }} onClose={onClose} />
    </QueryClientProvider>,
  )
  return { pause, onClose, user: userEvent.setup() }
}

describe('PauseChannelDialog', () => {
  afterEach(() => vi.restoreAllMocks())

  it('取消确认不发暂停请求', async () => {
    const { pause, onClose, user } = openDialog()
    await user.click(screen.getByRole('button', { name: '取消' }))
    expect(onClose).toHaveBeenCalledOnce()
    expect(pause).not.toHaveBeenCalled()
  })

  it('暂停失败保留原因，重试成功才关闭', async () => {
    const { pause, onClose, user } = openDialog()
    pause.mockRejectedValueOnce(new Error('暂时不可用'))
    const confirm = screen.getByRole('button', { name: '确认暂停' })
    await user.click(confirm)
    expect(await screen.findByRole('alert')).toHaveTextContent('暂时不可用')
    expect(onClose).not.toHaveBeenCalled()
    await user.click(confirm)
    await waitFor(() => expect(onClose).toHaveBeenCalledOnce())
    expect(pause).toHaveBeenCalledTimes(2)
    expect(pause).toHaveBeenLastCalledWith(42)
  })

  it('暂停请求完成前禁止重复提交和关闭弹窗', async () => {
    const { pause, onClose, user } = openDialog()
    let finish!: () => void
    pause.mockReturnValueOnce(
      new Promise<void>((resolve) => {
        finish = resolve
      }),
    )
    const confirm = screen.getByRole('button', { name: '确认暂停' })
    await user.click(confirm)
    await waitFor(() => expect(confirm).toBeDisabled())
    expect(screen.getByRole('button', { name: '关闭' })).toBeDisabled()
    expect(screen.getByRole('button', { name: '取消' })).toBeDisabled()
    await user.keyboard('{Escape}')
    await user.click(confirm)
    expect(pause).toHaveBeenCalledOnce()
    expect(onClose).not.toHaveBeenCalled()
    finish()
    await waitFor(() => expect(onClose).toHaveBeenCalledOnce())
  })
})
