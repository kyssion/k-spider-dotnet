import { useMemo } from 'react'
import type { ChannelCategoryView } from '../../api/types'
import { cn } from '../../lib/cn'
import { Icon } from '../../components/ui/Icon'

/** 分类树属性；selectedId 为 null 表示不限分类。 */
export interface CategoryTreeProps {
  categories: ChannelCategoryView[]
  selectedId: number | string | null
  onSelect: (id: number | null) => void
}

/** 树节点；children 按 sortNo 排序。 */
interface TreeNode {
  category: ChannelCategoryView
  children: TreeNode[]
}

/** 由 parentId 构建层级树；孤儿节点（父不存在）按根处理，避免数据脏时丢节点。 */
function buildTree(categories: ChannelCategoryView[]): TreeNode[] {
  const sorted = [...categories].sort((a, b) => a.sortNo - b.sortNo)
  const nodes = new Map<number, TreeNode>()
  for (const category of sorted) {
    nodes.set(category.id, { category, children: [] })
  }
  const roots: TreeNode[] = []
  for (const node of nodes.values()) {
    const parent = node.category.parentId === null ? undefined : nodes.get(node.category.parentId)
    if (parent) {
      parent.children.push(node)
    } else {
      roots.push(node)
    }
  }
  return roots
}

/**
 * 渠道分类树：站点 → 模块 → 栏目。
 *
 * 点击节点按分类筛选渠道；「全部」清除筛选。空分类显示空态而不是错误。
 */
export function CategoryTree({ categories, selectedId, onSelect }: CategoryTreeProps) {
  const roots = useMemo(() => buildTree(categories), [categories])

  return (
    <nav aria-label="渠道分类" className="max-h-56 space-y-1 overflow-auto p-3 lg:max-h-[70vh]">
      <TreeButton
        label="全部渠道"
        depth={0}
        active={selectedId === null}
        onClick={() => onSelect(null)}
      />
      {roots.length === 0 ? (
        <p className="px-3 py-4 text-center text-[13px] text-muted-foreground">暂无分类</p>
      ) : (
        roots.map((node) => (
          <TreeBranch
            key={node.category.id}
            node={node}
            depth={0}
            selectedId={selectedId}
            onSelect={onSelect}
          />
        ))
      )}
    </nav>
  )
}

/** 递归渲染一个分类分支。 */
function TreeBranch({
  node,
  depth,
  selectedId,
  onSelect,
}: {
  node: TreeNode
  depth: number
  selectedId: CategoryTreeProps['selectedId']
  onSelect: (id: number | null) => void
}) {
  return (
    <div>
      <TreeButton
        label={node.category.name + (node.category.status === 'disabled' ? '（停用）' : '')}
        depth={depth}
        active={selectedId === node.category.id}
        onClick={() => onSelect(node.category.id)}
      />
      {node.children.map((child) => (
        <TreeBranch
          key={child.category.id}
          node={child}
          depth={depth + 1}
          selectedId={selectedId}
          onSelect={onSelect}
        />
      ))}
    </div>
  )
}

/** 树节点按钮；缩进表达层级，aria-pressed 表达选中。 */
function TreeButton({
  label,
  depth,
  active,
  onClick,
}: {
  label: string
  depth: number
  active: boolean
  onClick: () => void
}) {
  return (
    <button
      type="button"
      aria-pressed={active}
      onClick={onClick}
      style={{ paddingLeft: `${12 + depth * 16}px` }}
      className={cn(
        'flex w-full items-center gap-2 rounded-md py-2.5 pr-3 text-left text-[13px] transition-colors',
        active
          ? 'bg-secondary font-medium text-primary'
          : 'text-muted-foreground hover:bg-muted hover:text-foreground',
      )}
    >
      <Icon name={depth ? 'folder' : 'layers'} className="shrink-0" />
      <span className="truncate" title={label}>
        {label}
      </span>
    </button>
  )
}
