import { Link } from 'react-router-dom'
import { DataTable, TableToolbar } from '../../components/data/DataTable'
import { updatedColumn } from '../../components/data/recordColumns'
import { Pagination } from '../../components/data/Pagination'
import { ErrorState } from '../../components/feedback/ErrorState'
import { articleState, publicationTime } from './articleMetadata'
import type { useArticles } from './queries'

/** 片段只能作为文本展示，关键词中的正则符号或标签均为普通字符。
 * @param text 服务端截取的原文。
 * @param term 已去除首尾空格的关键词。
 * @returns 首次命中高亮的文本片段。
 */
function matchContext(text: string, term: string) {
  const index = text.toLowerCase().indexOf(term.toLowerCase())
  return (
    <p className="mt-1 max-w-xl text-xs break-words whitespace-normal text-muted-foreground">
      {index < 0 || !term ? (
        text
      ) : (
        <>
          {text.slice(0, index)}
          <mark>{text.slice(index, index + term.length)}</mark>
          {text.slice(index + term.length)}
        </>
      )}
    </p>
  )
}

/** 只消费当前查询快照，分页和阅读都由调用方发起。
 * @param query 列表数据和同一查询的重试入口。
 * @param term 已提交的关键词，未提交的编辑不影响高亮。
 * @param onOpen 按文章编号打开正文，详情编号仅供展示。
 * @param onPageChange 普通列表的翻页入口。
 * @returns 加工结果、错误提示及分页控件。
 */
export function renderArticleTable(
  query: ReturnType<typeof useArticles>,
  term: string,
  onOpen: (id: number) => void,
  onPageChange: (page: number) => void,
) {
  const { data } = query
  return (
    <>
      <TableToolbar label="加工结果" icon="panel" total={data?.total} />
      {query.isError ? (
        <ErrorState message={query.error.message} onRetry={() => void query.refetch()} />
      ) : (
        <>
          <DataTable
            rows={data?.items ?? []}
            loading={query.isPending}
            rowKey={(row) => row.id}
            ariaLabel="文章结果"
            emptyTitle="没有匹配的文章"
            columns={[
              {
                key: 'title',
                header: '标题',
                slot: 'title',
                render: (row) => (
                  <div>
                    <button
                      type="button"
                      className="panel-link text-left break-all"
                      onClick={() => onOpen(row.id)}
                    >
                      {row.title || '详情 #' + row.detailId + ' · ' + row.lastError}
                    </button>
                    {row.matchContext && matchContext(row.matchContext, term)}
                  </div>
                ),
              },
              {
                key: 'channel',
                header: '渠道',
                render: (row) => (
                  <Link className="panel-link" to={'/articles?channelId=' + row.channelId}>
                    {row.channelName} #{row.channelId}
                  </Link>
                ),
              },
              { key: 'detail', header: '详情编号', render: (row) => '#' + row.detailId },
              { key: 'status', header: '加工状态', slot: 'status', render: articleState },
              { key: 'published', header: '发布时间', render: publicationTime },
              updatedColumn('最近加工'),
            ]}
          />
          {data && <Pagination {...data} onPageChange={onPageChange} />}
        </>
      )}
    </>
  )
}
