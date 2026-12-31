import { useRef, useState } from 'react'
import { ErrorState } from '../../components/feedback/ErrorState'
import { LoadingState } from '../../components/feedback/LoadingState'
import { Button } from '../../components/ui/Button'
import { Card } from '../../components/ui/Card'
import { Icon } from '../../components/ui/Icon'
import { CategoryTree } from './CategoryTree'
import type { Editor } from './configuration'
import type { useChannelCategories } from './queries'

/** 复用页面的分类查询，展开状态只影响窄屏展示。 */
interface Props {
  /** 查询失败时保留重试入口，窄屏也要让错误可见。 */
  categories: ReturnType<typeof useChannelCategories>
  /** 仅 null 表示全部。超出安全范围的文本筛选不能匹配编辑目标。 */
  categoryId: number | string | null
  /** 由页面合并其余筛选并重置页码。 */
  onSelect: (id: number | null) => void
  /** 把本次选中的分类快照交给页面，避免刷新时换成其他编辑对象。 */
  onEdit: (editor: Editor) => void
}

/** 收起树时把焦点交还折叠按钮，避免键盘焦点留在不可见的树中。 */
export function CategoryPanel({ categories, categoryId, onSelect, onEdit }: Props) {
  // 平板和手机收起分类树，标题仍显示 URL 中当前生效的筛选条件。
  const [categoriesOpen, setCategoriesOpen] = useState(false)
  const categoryToggle = useRef<HTMLButtonElement>(null)
  const selected = categories.data?.find((c) => c.id === categoryId)
  const categoryName = categoryId === null ? '全部渠道' : (selected?.name ?? `分类 #${categoryId}`)

  return (
    <Card>
      <div className="panel-head hidden border-b lg:flex">
        <div className="panel-title">
          <Icon name="folder" />
          渠道分类
        </div>
      </div>
      <button
        type="button"
        ref={categoryToggle}
        className="panel-head w-full flex-nowrap rounded-lg hover:bg-muted lg:hidden"
        aria-expanded={categoriesOpen || categories.isError}
        disabled={categories.isError}
        aria-controls="channel-categories"
        onClick={() => setCategoriesOpen(!categoriesOpen)}
      >
        <span className="panel-title shrink-0">
          <Icon name="folder" />
          渠道分类
        </span>
        <span className="ml-auto truncate text-sm text-primary">{categoryName}</span>
        {!categories.isError && (
          <Icon
            name="chevron-down"
            className={`shrink-0 transition-transform ${categoriesOpen ? 'rotate-180' : ''}`}
          />
        )}
      </button>
      <div
        id="channel-categories"
        className={
          categoriesOpen || categories.isError ? 'border-t lg:border-0' : 'hidden lg:block'
        }
      >
        {categories.isLoading ? (
          <LoadingState label="正在加载分类…" />
        ) : categories.isError ? (
          <ErrorState
            message={categories.error.message}
            onRetry={() => void categories.refetch()}
          />
        ) : (
          <CategoryTree
            categories={categories.data ?? []}
            selectedId={categoryId}
            onSelect={(id) => {
              onSelect(id)
              if (categoriesOpen) {
                setCategoriesOpen(false)
                categoryToggle.current?.focus({ preventScroll: true })
              }
            }}
          />
        )}
      </div>
      {selected && (
        <div className="flex flex-wrap items-center gap-1 border-t p-3">
          <p className="w-full truncate text-xs text-muted-foreground" title={selected.path}>
            {selected.path}
          </p>
          <Button
            size="sm"
            variant="ghost"
            onClick={() => onEdit({ kind: 'category', item: selected })}
          >
            编辑分类
          </Button>
          <Button
            size="sm"
            variant="ghost"
            className="text-destructive"
            onClick={() => onEdit({ kind: 'category', item: selected, remove: true })}
          >
            删除分类
          </Button>
        </div>
      )}
    </Card>
  )
}
