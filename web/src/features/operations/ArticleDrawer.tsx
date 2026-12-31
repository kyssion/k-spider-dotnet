import { useState } from 'react'
import { Link } from 'react-router-dom'
import { articleState, publicationTime } from './articleMetadata'
import { useArticle } from './queries'
import { PayloadPanel } from '../raw-data/Reader'
import { Button } from '../../components/ui/Button'
import { Dialog } from '../../components/ui/Dialog'
import { TableTime } from '../../components/data/DataTable'
import { LoadingState } from '../../components/feedback/LoadingState'
import { ErrorState } from '../../components/feedback/ErrorState'

interface ReaderProps {
  /** 当前文章编号，切换时重建抽屉并退出原文模式。 */
  id: number
  /** 当前筛选结果中没有相邻记录时禁用对应方向。 */
  previous?: () => void
  /** 末页最后一篇不允许继续前进。 */
  next?: () => void
  /** 跨页等待期间禁止重复翻页。 */
  moving?: boolean
  /** 遇到空页或查询错误时保留当前文章。 */
  moveError?: string
  /** 退出后由阅读页面使在途翻页失效。 */
  onClose: () => void
}

/** 正文和原文共用已核实的详情编号，不信任历史链接中的非网页协议。 */
export function ArticleDrawer({ id, onClose, previous, next, moving, moveError }: ReaderProps) {
  const query = useArticle(id)
  const [raw, setRaw] = useState(false)
  const article = query.data
  return (
    <Dialog
      placement="right"
      open
      title={'文章 #' + id}
      onClose={onClose}
      footer={
        <>
          {moveError && (
            <span className="text-sm text-destructive" role="alert">
              {moveError}
            </span>
          )}
          <Button variant="outline" disabled={moving || !previous} onClick={previous}>
            上一篇
          </Button>
          <Button variant="outline" disabled={moving || !next} onClick={next}>
            下一篇
          </Button>
        </>
      }
    >
      {query.isError ? (
        <ErrorState message={query.error.message} onRetry={() => void query.refetch()} />
      ) : !article ? (
        <LoadingState />
      ) : (
        <div className="space-y-4 text-sm">
          {articleState(article)}
          <h2 className="text-xl font-semibold break-words">{article.title || '解析失败'}</h2>
          <div className="flex flex-wrap items-center gap-3 text-muted-foreground">
            <Link to={'/channels/' + article.channelId} className="panel-link">
              {article.channelName}
            </Link>
            <span>发布时间 · {publicationTime(article)}</span>
            <span>
              最近加工 · <TableTime value={article.updatedAt} absolute />
            </span>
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
              {article.inputState === 'current' && article.nextRetryAt && (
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
