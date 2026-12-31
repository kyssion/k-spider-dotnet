import { Link } from 'react-router-dom'
import { useListParams } from '../../lib/useListParams'
import { diagnosisPath } from '../../lib/diagnostics'
import { useState } from 'react'
import type { ArticleFault, DetailFault } from '../../api/endpoints/operations'
import { DataTable, TableTime, TableToolbar } from '../../components/data/DataTable'
import { ErrorState } from '../../components/feedback/ErrorState'
import { Button } from '../../components/ui/Button'
import { Card } from '../../components/ui/Card'
import { Dialog } from '../../components/ui/Dialog'
import { useFaults, useResumeFault } from './queries'
import { useRecoveryTarget } from './useDiagnosticNavigation'

/** 将存储拒写和内容解析失败分开处理，暂停操作始终指向打开对话框时的版本。
 * @param props 指定隔离阶段，列表、游标和恢复请求独立维护。
 * @param props.kind 详情采集或增量加工。
 * @returns 当前阶段的故障及人工恢复入口。
 */
export function FaultPanel(props: { kind: 'article' | 'detail' }) {
  const label = props.kind === 'detail' ? '详情' : '增量'
  const params = useListParams()
  const [history, setHistory] = useState<number[]>([0])
  const [selected, setSelected] = useRecoveryTarget<ArticleFault | DetailFault>()
  const query = useFaults(props.kind, history.at(-1) ?? 0)
  const resume = useResumeFault(props.kind)
  const rows = query.data ?? []
  return (
    <Card>
      <TableToolbar icon="layers" label={label + '写入隔离'} />
      {query.isError ? (
        <ErrorState message={query.error.message} onRetry={() => void query.refetch()} />
      ) : (
        <DataTable
          ariaLabel={label + '写入隔离'}
          rows={rows}
          rowKey={(row) => row.id}
          emptyTitle={query.isPending ? '正在核对输入' : '本页暂无待处理记录'}
          columns={[
            {
              key: 'detail',
              header: props.kind === 'detail' ? '资源' : '原文',
              slot: 'title',
              render: (row) =>
                'sourceId' in row ? (
                  <Link
                    className="panel-link"
                    to={'/raw-data/sources/' + row.sourceId + '?channelId=' + row.channelId}
                  >
                    渠道 #{row.channelId} · 资源 #{row.sourceId}
                  </Link>
                ) : (
                  <Link className="panel-link" to={diagnosisPath(row.channelId, params)}>
                    渠道 #{row.channelId} · 详情 #{row.detailId}
                  </Link>
                ),
            },
            {
              key: 'version',
              header: props.kind === 'detail' ? '最近拒写' : '输入版本',
              render: (row) => (
                <TableTime value={'updatedAt' in row ? row.updatedAt : row.inputTime} absolute />
              ),
            },
            {
              key: 'error',
              header: '最近错误',
              render: (row) => row.lastError + ' × ' + row.attempts,
            },
            {
              key: 'next',
              header: '下次尝试',
              render: (row) =>
                row.nextAttemptAt ? (
                  <TableTime value={row.nextAttemptAt} absolute />
                ) : (
                  <Button
                    size="sm"
                    variant="outline"
                    disabled={resume.isPending}
                    onClick={() => {
                      resume.reset()
                      setSelected(row)
                    }}
                  >
                    恢复{label} #{row.id}
                  </Button>
                ),
            },
          ]}
        />
      )}
      {(history.length > 1 || rows.length === 100) && (
        <div className="flex gap-2 p-3">
          <Button disabled={history.length === 1} onClick={() => setHistory(history.slice(0, -1))}>
            上一批
          </Button>
          <Button
            disabled={rows.length < 100}
            onClick={() => setHistory([...history, rows[rows.length - 1].id])}
          >
            下一批
          </Button>
        </div>
      )}
      {selected && (
        <Dialog
          open
          title={'恢复' + label + '写入'}
          busy={resume.isPending}
          onClose={() => setSelected()}
          footer={
            <Button
              loading={resume.isPending}
              disabled={resume.isError}
              onClick={() => resume.mutate(selected.id, { onSuccess: () => setSelected() })}
            >
              确认恢复{label}
            </Button>
          }
        >
          <p>
            请确认已排除存储故障。
            {'sourceId' in selected
              ? '资源 #' + selected.sourceId + ' 将在后续采集轮次重新参与回填。'
              : '详情 #' + selected.detailId + ' 将重新进入增量选择，仍受同版本重放隔离约束。'}
          </p>
          {resume.error && <p role="alert">{resume.error.message}。请关闭后重新核对。</p>}
        </Dialog>
      )}
    </Card>
  )
}
