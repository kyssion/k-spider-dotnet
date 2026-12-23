import { useMemo, useState } from 'react'
import { Link } from 'react-router-dom'
import type { RawItem } from '../../api/endpoints/raw-data'
import { Pagination } from '../../components/data/Pagination'
import { TableTime } from '../../components/data/DataTable'
import { ErrorState } from '../../components/feedback/ErrorState'
import { LoadingState } from '../../components/feedback/LoadingState'
import { Badge } from '../../components/ui/Badge'
import { Button } from '../../components/ui/Button'
import { Card } from '../../components/ui/Card'
import { Select } from '../../components/ui/Select'
import { formatBytes } from '../../lib/format'
import { decodePayload } from './preview'
import { useDetails, useRaw } from './queries'

import { dataLabels, execLabels } from './labels'
/** 执行状态与内容状态相互独立，列表保留两者并标注采集时间。 */
export function Metadata({ item, absolute = false }: { item: RawItem; absolute?: boolean }) {
  return (
    <span className="block space-y-1.5 text-xs text-muted-foreground">
      <span className="flex flex-wrap items-center gap-2">
        <Badge
          tone={
            item.execStatus === 'failed'
              ? 'danger'
              : item.execStatus === 'success'
                ? 'success'
                : 'info'
          }
        >
          {execLabels[item.execStatus] ?? item.execStatus}
        </Badge>
        {dataLabels[item.dataStatus] ?? item.dataStatus} · {formatBytes(item.rawSize)}
      </span>
      <span className="block break-all">
        {item.adapter} · #{item.id}
      </span>
      <span className="block">
        创建 <TableTime value={item.createTime} absolute={absolute} />
        · 更新 <TableTime value={item.updateTime} absolute={absolute} />
      </span>
    </span>
  )
}

/** 切换详情后重新挂载，清除上一次的复制提示和显示模式。 */
function Content({ raw, name }: { raw: string; name: string }) {
  const decoded = useMemo(() => {
    try {
      return decodePayload(raw)
    } catch {
      return null
    }
  }, [raw])
  const [segment, setSegment] = useState(0)
  const [original, setOriginal] = useState(false)
  const [feedback, setFeedback] = useState('')
  if (!decoded) return <p role="alert">原始载荷编码无效</p>
  const { bytes, text, preview, formatted, truncated, segments } = decoded
  const current = Math.min(segment, (segments?.length || 1) - 1)
  /** 下载原始字节，使用固定文件名并在浏览器接收后释放 URL。 */
  function download() {
    const url = URL.createObjectURL(new Blob([bytes], { type: 'application/octet-stream' }))
    const anchor = document.createElement('a')
    anchor.href = url
    anchor.download = name + '.bin'
    anchor.click()
    setTimeout(() => URL.revokeObjectURL(url), 1000)
  }
  /** 复制完整原文，拒绝时保留手动选取入口。 */
  async function copy() {
    if (text === undefined) return
    try {
      await navigator.clipboard.writeText(text)
      setFeedback('已复制原文')
    } catch {
      setFeedback('复制失败，请手动选择文本')
    }
  }
  return (
    <>
      <div className="flex flex-wrap items-center gap-2">
        {formatted && (
          <Button size="sm" variant="secondary" onClick={() => setOriginal(!original)}>
            {original ? '格式化 JSON' : '查看原文'}
          </Button>
        )}
        {text !== undefined && (
          <Button size="sm" variant="outline" onClick={() => void copy()}>
            复制原文
          </Button>
        )}
        <Button size="sm" variant="outline" onClick={download}>
          下载原始文件
        </Button>
        <span role="status" className="text-xs text-muted-foreground">
          {feedback}
        </span>
      </div>
      {text === undefined && <p>二进制或非 UTF-8 内容，显示十六进制预览。</p>}
      {truncated && !segments && <p>预览已截断，下载可获取完整内容。</p>}
      {segments && segments.length > 1 && (
        <nav aria-label="原文分段" className="flex flex-wrap items-center gap-2">
          <Button
            size="sm"
            variant="outline"
            disabled={current === 0}
            onClick={() => setSegment(current - 1)}
          >
            上一段
          </Button>
          <span aria-live="polite">
            第 {current + 1} / {segments.length} 段
          </span>
          <Button
            size="sm"
            variant="outline"
            disabled={current === segments.length - 1}
            onClick={() => setSegment(current + 1)}
          >
            下一段
          </Button>
        </nav>
      )}
      <pre
        key={current}
        className="max-h-[60vh] overflow-auto rounded-md bg-muted p-4 font-mono text-xs leading-5 break-all whitespace-pre-wrap"
      >
        {!bytes.length
          ? '载荷为空'
          : !original && formatted
            ? formatted
            : (segments?.[current] ?? preview)}
      </pre>
    </>
  )
}

/** 从详情返回资源时不使用详情缓存，核对归属后才展示正文。 */
export function PayloadPanel({ id, sourceId }: { id: number | null; sourceId: number }) {
  const query = useRaw(id ?? sourceId, id !== null)
  if (query.isError)
    return <ErrorState message={query.error.message} onRetry={() => void query.refetch()} />
  const item = query.data
  if (!item) return <LoadingState />
  if (
    item.id !== (id ?? sourceId) ||
    item.rawEncoding !== 'base64' ||
    ('sourceId' in item ? item.sourceId !== sourceId || id === null : id !== null)
  )
    return <ErrorState message="记录与当前资源不匹配" />
  return (
    <div className="space-y-3 break-all">
      {'channelId' in item ? (
        <Link to={'/channels/' + item.channelId} className="panel-link">
          {item.channelName}
        </Link>
      ) : (
        <p className="text-xs text-muted-foreground">请求地址 · {item.fetchUrl}</p>
      )}
      <h3 className="font-medium">{item.recordKey}</h3>
      <Metadata item={item} absolute />
      <Content
        key={(id === null ? 'source-' : 'detail-') + item.id}
        raw={item.rawBase64}
        name={(id === null ? 'source-' : 'detail-') + item.id}
      />
    </div>
  )
}

/** 详情目录独立翻页。目录缺失或读取失败时，仍允许核对资源原文。 */
export function Reader({ sourceId, back }: { sourceId: number; back: string }) {
  const [page, setPage] = useState(1)
  const [id, setId] = useState<number | null>(null)
  const details = useDetails(sourceId, page)
  const data = details.data
  // 刷新后若当前详情已不在本页，避免选择框显示资源、正文仍展示旧详情。
  const selected = data?.items.some((item) => item.id === id) ? id : null
  return (
    <Card className="min-w-0">
      <div className="panel-head border-b">
        <h2 className="panel-title">资源 #{sourceId}</h2>
        <Link to={back} className="panel-link">
          返回列表
        </Link>
      </div>
      <div className="space-y-4 p-4 text-sm">
        {details.isError ? (
          <ErrorState message={details.error.message} onRetry={() => void details.refetch()} />
        ) : !data ? (
          <LoadingState label="正在读取详情目录…" />
        ) : data.total === 0 ? (
          <p className="text-muted-foreground">暂无关联详情，可阅读资源原文。</p>
        ) : (
          <>
            <Select
              label={'阅读内容 · ' + data.total + ' 条详情'}
              value={selected ?? ''}
              onChange={(e) => setId(Number(e.target.value) || null)}
            >
              <option value="">资源原文</option>
              {data.items.map((item) => (
                <option key={item.id} value={item.id}>
                  详情 #{item.id} · {item.recordKey} ·{' '}
                  {execLabels[item.execStatus] ?? item.execStatus} · {formatBytes(item.rawSize)}
                </option>
              ))}
            </Select>
            {data.total > data.pageSize && (
              <Pagination
                {...data}
                onPageChange={(p) => {
                  setPage(p)
                  setId(null)
                }}
              />
            )}
          </>
        )}
        <PayloadPanel key={selected ?? 'source'} id={selected} sourceId={sourceId} />
      </div>
    </Card>
  )
}
