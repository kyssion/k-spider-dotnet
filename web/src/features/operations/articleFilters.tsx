import type { ArticleFilters } from '../../api/endpoints/operations'
import { Button } from '../../components/ui/Button'
import { Input } from '../../components/ui/Input'
import { Select } from '../../components/ui/Select'
import { filterFields, patchParams } from '../../lib/listParams'

/** URL 变化时重建表单，普通查询刷新保留尚未提交的输入。
 * @param formKey 当前地址的查询串。
 * @param filters 已提交的条件，渠道号保留原始文本。
 * @param onChange 提交或重置都从第一页开始，由页面执行导航。
 * @returns 只提交文章筛选字段的表单。
 */
export function renderArticleFilters(
  formKey: string,
  filters: ArticleFilters,
  onChange: (params: URLSearchParams) => void,
) {
  return (
    <form
      key={formKey}
      className="flex flex-wrap items-end gap-3 border-b p-4"
      onSubmit={(e) => {
        e.preventDefault()
        const values = filterFields(e.currentTarget, [
          'q',
          'channelId',
          'status',
          'publishedFrom',
          'publishedTo',
        ])
        onChange(patchParams(undefined, values))
      }}
    >
      {/* 筛选项装不下时换行，不能把搜索框挤到只剩内边距。 */}
      <div className="min-w-48 flex-1">
        <Input
          name="q"
          label="关键词"
          maxLength={200}
          placeholder="搜索标题、正文"
          defaultValue={filters.q}
        />
      </div>
      <Input
        name="channelId"
        type="number"
        label="渠道编号"
        placeholder="全部渠道"
        min={1}
        defaultValue={filters.channelId}
      />
      <Select label="加工状态" name="status" defaultValue={filters.status}>
        <option value="">全部状态</option>
        <option value="success">成功</option>
        <option value="failed">失败</option>
      </Select>
      <Input
        type="date"
        name="publishedFrom"
        label="发布起日（东八区）"
        defaultValue={filters.publishedFrom}
      />
      <Input
        type="date"
        name="publishedTo"
        label="发布止日（东八区）"
        defaultValue={filters.publishedTo}
      />
      <Button type="submit">搜索</Button>
      <Button variant="outline" type="reset" onClick={() => onChange(new URLSearchParams())}>
        重置
      </Button>
    </form>
  )
}
