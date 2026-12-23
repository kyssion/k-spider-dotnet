import { useState } from 'react'
import { Link } from 'react-router-dom'
import { useArticle } from './queries'
import { PayloadPanel } from '../raw-data/Reader'
import { Button } from '../../components/ui/Button'
import { Dialog } from '../../components/ui/Dialog'
import { TableTime } from '../../components/data/DataTable'
import { LoadingState } from '../../components/feedback/LoadingState'
import { ErrorState } from '../../components/feedback/ErrorState'

/** 正文和原文共用已核实的详情编号，不信任历史链接中的非网页协议。 */
export function ArticleDrawer({ id, onClose }: { id: number; onClose: () => void }) {
  const query = useArticle(id)
  const [raw, setRaw] = useState(false)
  const article = query.data
  return (
    <Dialog placement="right" open title={'文章 #' + id} onClose={onClose}>
      {query.isError ? (
        <ErrorState message={query.error.message} onRetry={() => void query.refetch()} />
      ) : !article ? (
        <LoadingState />
      ) : (
        <div className="space-y-4 text-sm">
          <h2 className="text-xl font-semibold break-words">{article.title || '解析失败'}</h2>
          <div className="flex flex-wrap items-center gap-3 text-muted-foreground">
            <Link to={'/channels/' + article.channelId} className="panel-link">
              {article.channelName}
            </Link>
            <TableTime value={article.updatedAt} absolute />
            {/^https?:[/][/]/i.test(article.sourceUrl) && (
              <a href={article.sourceUrl} target="_blank" rel="noreferrer" className="panel-link">
                访问来源
              </a>
            )}
          </div>
          <div className="flex flex-wrap items-center gap-3">
            <Button variant="outline" size="sm" onClick={() => setRaw(!raw)}>
              {raw ? '返回文章' : '核对原文 #' + article.detailId}
            </Button>
            <Link className="panel-link" to={'/raw-data/sources/' + article.sourceId}>
              关联资源
            </Link>
            <Link className="panel-link" to={'/operations?detail=' + article.detailId}>
              重放此条
            </Link>
          </div>
          {raw ? (
            <PayloadPanel id={article.detailId} sourceId={article.sourceId} />
          ) : article.status === 'failed' ? (
            <div className="space-y-2">
              <p className="text-destructive">
                {article.lastError} · 失败 {article.failCount} 次
              </p>
              {article.nextRetryAt && (
                <p>
                  下次可重试 <TableTime value={article.nextRetryAt} absolute />
                </p>
              )}
            </div>
          ) : (
            <article className="leading-7 break-words whitespace-pre-wrap">{article.body}</article>
          )}
        </div>
      )}
    </Dialog>
  )
}
