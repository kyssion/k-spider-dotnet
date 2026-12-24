import { useState } from 'react'
import type { ArticleFault } from '../../api/endpoints/operations'
import { DataTable, TableTime, TableToolbar } from '../../components/data/DataTable'
import { ErrorState } from '../../components/feedback/ErrorState'
import { Button } from '../../components/ui/Button'
import { Card } from '../../components/ui/Card'
import { Dialog } from '../../components/ui/Dialog'
import { useArticleFaults, useResumeFault } from './queries'

/** 将存储拒写和内容解析失败分开处理，暂停操作始终指向打开对话框时的版本。 */
export function FaultPanel() {
  const [history, setHistory] = useState<number[]>([0])
  const [selected, setSelected] = useState<ArticleFault>()
  const query = useArticleFaults(history.at(-1) ?? 0)
  const resume = useResumeFault()
  const rows = query.data ?? []
  return (
    <Card>
      <TableToolbar icon="layers" label="增量写入隔离" />
      {query.isError ? (
        <ErrorState message={query.error.message} onRetry={() => void query.refetch()} />
      ) : (
        <DataTable
          ariaLabel="增量写入隔离"
          rows={rows}
          rowKey={(row) => row.id}
          emptyTitle={query.isPending ? '正在核对输入' : '本页暂无待处理记录'}
          columns={[
            {
              key: 'detail',
              header: '原文',
              slot: 'title',
              render: (row) => '渠道 #' + row.channelId + ' · 详情 #' + row.detailId,
            },
            {
              key: 'version',
              header: '输入版本',
              render: (row) => <TableTime value={row.inputTime} absolute />,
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
                    onClick={() => {
                      resume.reset()
                      setSelected(row)
                    }}
                  >
                    恢复增量 #{row.id}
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
          title="恢复增量写入"
          busy={resume.isPending}
          onClose={() => setSelected(undefined)}
          footer={
            <Button
              loading={resume.isPending}
              onClick={() =>
                resume.mutate(selected.id, {
                  onSuccess: () => setSelected(undefined),
                  onError: () => void query.refetch(),
                })
              }
            >
              确认恢复增量
            </Button>
          }
        >
          <p>
            请确认已排除存储故障。详情 #{selected.detailId}{' '}
            将重新进入增量选择，仍受同版本重放隔离约束。
          </p>
          {resume.error && <p role="alert">{resume.error.message}</p>}
        </Dialog>
      )}
    </Card>
  )
}
