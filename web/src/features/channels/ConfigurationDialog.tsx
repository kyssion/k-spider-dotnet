import { useMemo, useState, type FormEvent } from 'react'
import type { ChannelCategoryView } from '../../api/types'
import { Button } from '../../components/ui/Button'
import { Dialog } from '../../components/ui/Dialog'
import { adapterChoices } from './channelAdapters'
import { readChange, type Editor } from './configuration'
import { CategoryFields, ChannelFields } from './ConfigurationFields'
import { useAdapters, useWriteConfiguration } from './queries'

/** 返回新增对象主键，列表可定位到新分类。 */
interface Props {
  editor: Editor
  categories: ChannelCategoryView[]
  selected: number | null
  onClose: () => void
  onSaved: (createdId?: number) => void
}

/** 写请求只在表单通过校验后提交。冲突提示放在固定页脚，长表单也可看到。 */
export function ConfigurationDialog({ editor, categories, selected, onClose, onSaved }: Props) {
  const { item, remove, kind } = editor
  const needsCatalog = kind === 'channel' && !remove
  const adapters = useAdapters(needsCatalog)
  const mutation = useWriteConfiguration()
  const [error, setError] = useState('')
  const title = (remove ? '删除' : item ? '编辑' : '新建') + (kind === 'channel' ? '渠道' : '分类')
  // 目录由查询缓存管理，只有目录变化才重新匹配预设。表单状态变化无需逐项扫描。
  const catalog = useMemo(() => adapterChoices(adapters.data ?? []), [adapters.data])
  // 目录刷新失败时保留已挂载的表单，但要等重试成功再提交，避免依据失效目录写入。
  const blocked =
    needsCatalog &&
    (!categories.length || adapters.isError || !adapters.data || (!item && !catalog.sources.length))

  /** 表单错误不关闭弹层，提交期间锁定写入。 */
  function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (mutation.isPending || blocked) return
    setError('')
    try {
      const change = readChange(editor, new FormData(event.currentTarget))
      mutation.mutate(change, { onSuccess: (result) => onSaved(result?.id) })
    } catch (cause) {
      setError(cause instanceof Error ? cause.message : '请检查输入')
    }
  }
  const message = error || mutation.error?.message
  return (
    <Dialog
      open
      title={title}
      placement={remove ? 'center' : 'right'}
      busy={mutation.isPending}
      onClose={onClose}
      footer={
        <>
          {message && (
            <p role="alert" className="w-full text-destructive">
              {message}
            </p>
          )}
          <Button variant="outline" disabled={mutation.isPending} onClick={onClose}>
            取消
          </Button>
          <Button
            type="submit"
            form="configuration"
            variant={remove ? 'danger' : 'primary'}
            disabled={blocked}
            loading={mutation.isPending}
          >
            {remove ? '确认删除' : '保存'}
          </Button>
        </>
      }
    >
      <form id="configuration" onSubmit={submit}>
        <fieldset disabled={mutation.isPending} className="min-w-0 space-y-4">
          {needsCatalog && adapters.isError && (
            <p role="alert">
              {adapters.error.message}{' '}
              <Button
                variant="outline"
                loading={adapters.isFetching}
                onClick={() => void adapters.refetch()}
              >
                重试
              </Button>
            </p>
          )}
          {remove ? (
            <p>
              确定删除「{editor.kind === 'channel' ? editor.item.channelName : editor.item.name}」？
              {kind === 'category'
                ? '仅可删除没有下级分类和渠道的空分类。'
                : '已有资源或任务的渠道需保留历史，可改用退役。'}
            </p>
          ) : editor.kind === 'category' ? (
            <CategoryFields item={editor.item} categories={categories} selected={selected} />
          ) : !categories.length ? (
            <p>请先新建分类，再配置渠道。</p>
          ) : !adapters.data ? (
            !adapters.isError && <p>正在读取适配器目录…</p>
          ) : !catalog.sources.length && !item ? (
            <p>尚无可用的列表适配器。请先部署包含列表适配器的 crawler，启动后会自动登记。</p>
          ) : (
            <ChannelFields
              item={editor.item}
              selected={selected}
              categories={categories}
              catalog={catalog}
            />
          )}
        </fieldset>
      </form>
    </Dialog>
  )
}
