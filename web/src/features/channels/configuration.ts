import type { ChannelCategoryView, ChannelView } from '../../api/types'
import type { ConfigurationWrite } from '../../api/endpoints/channels'
import { mergeExtra } from './crawl'

/** 表单始终针对打开时的快照，刷新列表不会重置未提交字段。 */
export type Editor =
  | { kind: 'category'; item?: ChannelCategoryView; remove?: false }
  | { kind: 'channel'; item?: ChannelView; remove?: false }
  | { kind: 'category'; item: ChannelCategoryView; remove: true }
  | { kind: 'channel'; item: ChannelView; remove: true }

/** 保留扩展 JSON 原文，防止大整数经过 JavaScript 序列化后失真。 */
export function readChange(editor: Editor, data: FormData): ConfigurationWrite {
  const id = editor.item?.id
  if (editor.remove)
    return {
      resource: editor.kind === 'category' ? 'channel-categories' : 'channels',
      id: editor.item.id,
      remove: true,
    }
  const field = (key: string) => String(data.get(key) ?? '').trim()
  const name = field('name')
  const status = field('status')
  if (!name) throw new Error('名称不能为空')
  if (editor.kind === 'category' && name.includes('/')) throw new Error('分类名称不能包含 /')
  if (editor.kind === 'category')
    return {
      resource: 'channel-categories',
      id,
      input: {
        name,
        status,
        parentId: Number(field('parent')) || null,
        sortNo: Number(field('sort')),
      },
    }
  const extraJson = mergeExtra(field('extra'), data)
  const scheduleJson = JSON.stringify({
    enabled: data.has('enabled'),
    ...(data.has('cron')
      ? { cron: field('cron'), timezone: field('timezone') }
      : { interval_seconds: Number(field('interval')) || undefined }),
  })
  return {
    resource: 'channels',
    id,
    input: {
      // 使用打开窗口时的原始时间串，经过 Date 转换会丢失 PostgreSQL 微秒精度。
      expectedUpdateTime: editor.item?.updateTime,
      channelName: name,
      status,
      categoryId: Number(field('category')),
      sourceAdapter: field('source'),
      detailAdapter: field('detail') || field('source'),
      writeMode: field('mode'),
      retentionDays: Number(field('days')) || null,
      scheduleJson,
      extraJson,
    },
  }
}
