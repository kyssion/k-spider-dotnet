import type { HostWait } from '../../api/endpoints/operations'
import { TableTime, TableToolbar } from '../../components/data/DataTable'
import { Badge } from '../../components/ui/Badge'
import { Button } from '../../components/ui/Button'
import { Card } from '../../components/ui/Card'

/** 仅当服务端给出核对编号时才允许发起人工恢复，普通冷却只展示截止时间。 */
interface Props {
  waits: HostWait[]
  onReview: (target: { host: string; id: string }) => void
}

/** 等待列表跟随监控快照刷新，确认操作的目标由外层单独保存。 */
export function HostWaitPanel({ waits, onReview }: Props) {
  return (
    <Card>
      <TableToolbar icon="clock" label="主机等待" />
      {waits.map(({ host, reviewId, cooldownUntil, leaseUntil, reason }) => (
        <div key={host} className="flex flex-wrap items-center gap-3 p-4 text-sm">
          <strong className="break-all">{host}</strong>
          {reviewId ? (
            <>
              <Badge tone="warning">释放待核对</Badge>
              {leaseUntil && <TableTime value={leaseUntil} absolute />}
              <Button onClick={() => onReview({ host, id: reviewId })}>核对主机</Button>
            </>
          ) : (
            <>
              {reason} · 冷却至 {cooldownUntil && <TableTime value={cooldownUntil} absolute />}
            </>
          )}
        </div>
      ))}
    </Card>
  )
}
