import { useState } from 'react'
import { Link } from 'react-router-dom'
import { DataTable } from '../../components/data/DataTable'
import { ErrorState } from '../../components/feedback/ErrorState'
import { LoadingState } from '../../components/feedback/LoadingState'
import { Button } from '../../components/ui/Button'
import { Card } from '../../components/ui/Card'
import { Dialog } from '../../components/ui/Dialog'
import { PayloadPanel } from '../raw-data/Reader'
import { useArticleQuality } from './queries'

/** 收起后卸载全量查询，运行指标可独立加载、刷新或报错。 */
export function ArticleQualityPanel() {
  const [open, setOpen] = useState(false)
  return (
    <Card className="min-w-0 p-4 text-sm">
      <details onToggle={(e) => setOpen(e.currentTarget.open)}>
        <summary className="cursor-pointer font-semibold">分渠道文章质量</summary>
        {open && <QualityTable />}
      </details>
    </Card>
  )
}

const percent = new Intl.NumberFormat('zh-CN', { style: 'percent', maximumFractionDigits: 2 })

/** 失败时不把旧计数当作新结果。样例按资源和详情编号核对，避免同一资源下选错稿件。 */
function QualityTable() {
  const query = useArticleQuality()
  const [sample, setSample] = useState<{ source: number; detail: number }>()
  if (query.isError)
    return (
      <ErrorState
        title="文章质量查询失败"
        message={query.error.message}
        onRetry={() => void query.refetch()}
      />
    )
  if (!query.data) return <LoadingState label="正在统计文章质量…" />
  return (
    <div className="mt-4 space-y-3">
      <div className="flex flex-wrap items-center justify-between gap-2">
        <p className="max-w-2xl text-xs text-muted-foreground">
          可读率按采集成功的详情计算。延迟取详情更新到最近一次成功加工的时间差，重放会改变数值。缺测表示没有有效样本。
        </p>
        <Button
          variant="outline"
          size="sm"
          loading={query.isFetching}
          onClick={() => void query.refetch()}
        >
          刷新文章质量
        </Button>
      </div>
      <DataTable
        ariaLabel="分渠道文章质量"
        emptyTitle="暂无渠道"
        rows={query.data}
        rowKey={(row) => row.channelId}
        columns={[
          {
            key: 'channel',
            header: '渠道',
            slot: 'title',
            render: (row) => (
              <Link
                className="panel-link max-w-48 break-all whitespace-normal"
                to={'/articles?channelId=' + row.channelId}
              >
                {row.name} #{row.channelId}
              </Link>
            ),
          },
          { key: 'sources', header: '资源总数', render: (row) => row.sources },
          { key: 'sourceFailures', header: '采集失败', render: (row) => row.sourceFailures },
          { key: 'details', header: '成功详情', render: (row) => row.details },
          { key: 'readable', header: '当前可读', render: (row) => row.readable },
          {
            key: 'rate',
            header: '可读率',
            render: (row) =>
              row.readableRate === null ? '缺测' : percent.format(row.readableRate),
          },
          { key: 'failed', header: '加工失败', render: (row) => row.failed },
          { key: 'waiting', header: '待加工', render: (row) => row.waiting },
          { key: 'unsupported', header: '未适配', render: (row) => row.unsupported },
          {
            key: 'lag',
            header: '延迟 P95',
            render: (row) => (row.lagP95Ms === null ? '缺测' : row.lagP95Ms + ' ms'),
          },
          {
            key: 'sample',
            header: '不可读样例',
            slot: 'actions',
            render: ({ sampleDetailId: detail, sampleSourceId: source }) =>
              detail && source && Number.isSafeInteger(detail) && Number.isSafeInteger(source) ? (
                <Button variant="outline" size="sm" onClick={() => setSample({ source, detail })}>
                  核对详情 #{detail}
                </Button>
              ) : (
                '—'
              ),
          },
        ]}
      />
      {sample && (
        <Dialog
          open
          placement="right"
          title={'详情 #' + sample.detail}
          onClose={() => setSample(undefined)}
        >
          <Link className="panel-link mb-3" to={'/raw-data/sources/' + sample.source}>
            查看资源 #{sample.source}
          </Link>
          <PayloadPanel id={sample.detail} sourceId={sample.source} />
        </Dialog>
      )}
    </div>
  )
}
