import { render, screen } from '@testing-library/react'
import { MemoryRouter } from 'react-router-dom'
import { describe, expect, it } from 'vitest'
import { AppShell } from './AppShell'

describe('AppShell', () => {
  it('renders navigation and content without user controls', () => {
    render(
      <MemoryRouter>
        <AppShell>
          <div>页面内容</div>
        </AppShell>
      </MemoryRouter>,
    )

    expect(screen.getAllByRole('link', { name: '渠道' }).length).toBeGreaterThan(0)
    expect(screen.getByText('页面内容')).toBeInTheDocument()
    expect(screen.getByRole('button', { name: '主题：跟随系统' })).toBeInTheDocument()
    // 用户系统暂缓期间无账号入口与登出（ADR 0014）。
    expect(screen.queryByRole('link', { name: '账号' })).not.toBeInTheDocument()
    expect(screen.queryByRole('button', { name: '退出登录' })).not.toBeInTheDocument()
  })
})
