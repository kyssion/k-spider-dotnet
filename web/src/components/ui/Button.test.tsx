import { render, screen } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { describe, expect, it, vi } from 'vitest'
import { Button, RefreshButton } from './Button'

describe('Button', () => {
  it('刷新中阻止重复请求，完成后恢复可用', async () => {
    const onClick = vi.fn()
    const { rerender } = render(<RefreshButton busy onClick={onClick} />)
    const refresh = screen.getByRole('button', { name: '刷新' })
    await userEvent.click(refresh)
    expect(onClick).not.toHaveBeenCalled()
    rerender(<RefreshButton busy={false} onClick={onClick} />)
    await userEvent.click(refresh)
    expect(onClick).toHaveBeenCalledOnce()
  })

  it('renders text and handles click', async () => {
    const onClick = vi.fn()
    render(<Button onClick={onClick}>保存</Button>)

    await userEvent.click(screen.getByRole('button', { name: '保存' }))

    expect(onClick).toHaveBeenCalledTimes(1)
  })

  it('disables and marks busy while loading', () => {
    render(<Button loading>保存</Button>)

    const button = screen.getByRole('button', { name: '保存' })
    expect(button).toBeDisabled()
    expect(button).toHaveAttribute('aria-busy', 'true')
  })

  it('keeps explicit submit type', () => {
    render(<Button type="submit">提交</Button>)
    expect(screen.getByRole('button', { name: '提交' })).toHaveAttribute('type', 'submit')
  })
})
