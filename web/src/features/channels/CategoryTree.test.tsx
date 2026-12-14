import { render, screen } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { describe, expect, it, vi } from 'vitest'
import { CategoryTree } from './CategoryTree'
import type { ChannelCategoryView } from '../../api/types'

/** 构造分类节点；默认 active。 */
function category(
  id: number,
  name: string,
  parentId: number | null,
  sortNo = 0,
): ChannelCategoryView {
  return { id, parentId, name, path: name, sortNo, status: 'active' }
}

describe('CategoryTree', () => {
  it('按层级渲染站点 → 模块 → 栏目', () => {
    render(
      <CategoryTree
        categories={[
          category(1, '财联社', null),
          category(2, '电报快讯', 1),
          category(3, '要闻', 2),
        ]}
        selectedId={null}
        onSelect={() => {}}
      />,
    )

    expect(screen.getByRole('button', { name: '财联社' })).toBeInTheDocument()
    expect(screen.getByRole('button', { name: '电报快讯' })).toBeInTheDocument()
    expect(screen.getByRole('button', { name: '要闻' })).toBeInTheDocument()
    // 层级用缩进表达：栏目按钮的缩进大于站点。
    const site = screen.getByRole('button', { name: '财联社' })
    const column = screen.getByRole('button', { name: '要闻' })
    expect(column.style.paddingLeft).not.toBe(site.style.paddingLeft)
  })

  it('点击分类回调对应 id，点击全部回调 null', async () => {
    const user = userEvent.setup()
    const onSelect = vi.fn()
    render(
      <CategoryTree
        categories={[category(1, '财联社', null)]}
        selectedId={null}
        onSelect={onSelect}
      />,
    )

    await user.click(screen.getByRole('button', { name: '财联社' }))
    expect(onSelect).toHaveBeenCalledWith(1)

    await user.click(screen.getByRole('button', { name: '全部渠道' }))
    expect(onSelect).toHaveBeenCalledWith(null)
  })

  it('选中节点带 aria-pressed', () => {
    render(
      <CategoryTree
        categories={[category(1, '财联社', null)]}
        selectedId={1}
        onSelect={() => {}}
      />,
    )

    expect(screen.getByRole('button', { name: '财联社' })).toHaveAttribute('aria-pressed', 'true')
    expect(screen.getByRole('button', { name: '全部渠道' })).toHaveAttribute(
      'aria-pressed',
      'false',
    )
  })

  it('空分类显示空态而不是错误', () => {
    render(<CategoryTree categories={[]} selectedId={null} onSelect={() => {}} />)

    expect(screen.getByText('暂无分类')).toBeInTheDocument()
  })
})
