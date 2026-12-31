import type { Article } from '../../api/endpoints/operations'
import { Badge } from '../../components/ui/Badge'
import { TableTime } from '../../components/data/DataTable'

/** 以输入状态优先标记历史结果，避免把旧的成功或重试计划误当作当前结果。
 * @param row 列表或详情中的文章。
 * @returns 加工状态或历史提示。
 */
export function articleState(row: Article) {
  if (row.inputState !== 'current')
    return (
      <Badge tone="warning">
        {row.inputState === 'unsupported' ? '当前原文暂不支持' : '原文待加工'} · 历史结果
      </Badge>
    )
  return row.status === 'success' ? (
    <Badge tone="success">成功</Badge>
  ) : (
    <Badge tone="danger">失败 {row.failCount} 次</Badge>
  )
}

/** 发布日期不可靠时，列表和正文都不能拿加工时间代替。
 * @param row 列表或详情中的文章。
 * @returns 本地绝对时间或未知提示。
 */
export function publicationTime(row: Article) {
  return row.publishedAt ? <TableTime value={row.publishedAt} absolute /> : '未知'
}
