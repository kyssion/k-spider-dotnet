import { useState, type FormEvent } from 'react'
import { useReplay } from './queries'
import { TableToolbar } from '../../components/data/DataTable'
import { Button } from '../../components/ui/Button'
import { Card } from '../../components/ui/Card'
import { Input } from '../../components/ui/Input'
import { Dialog } from '../../components/ui/Dialog'

/** 地址携带的详情号仅用于预填，写操作始终需要用户再次核对区间。 */
export function ReplayPanel({
  initial,
  onQueued,
}: {
  initial: string
  onQueued: (id: number) => void
}) {
  const replay = useReplay()
  const [range, setRange] = useState<{ fromId: number; toId: number }>()
  const [error, setError] = useState('')
  /** 对闭区间做本地校验，同时避免 JS 超大整数丢失精度。 */
  function prepare(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    replay.reset()
    const fields = new FormData(event.currentTarget)
    const fromId = Number(fields.get('from'))
    const toId = Number(fields.get('to'))
    if (
      !Number.isSafeInteger(fromId) ||
      !Number.isSafeInteger(toId) ||
      fromId < 1 ||
      fromId > toId
    ) {
      setError('请填写有效的详情编号，结束编号不能小于起始编号')
      return
    }
    setError('')
    setRange({ fromId, toId })
  }
  return (
    <Card>
      <TableToolbar label="范围重放" icon="refresh" />
      <div className="space-y-3 p-4 text-sm">
        <form className="flex flex-wrap items-end gap-3" onSubmit={prepare}>
          <Input
            name="from"
            required
            label="起始详情编号"
            type="number"
            min={1}
            defaultValue={initial}
          />
          <Input
            name="to"
            required
            label="结束详情编号"
            type="number"
            min={1}
            defaultValue={initial}
          />
          <Button type="submit">提交重放</Button>
        </form>
        <p className="text-muted-foreground">
          按详情编号重读已有原文，包含两个端点。周期加工进程会分批处理。
        </p>
        {error && (
          <p role="alert" className="text-destructive">
            {error}
          </p>
        )}
        {replay.data && <p role="status">重放作业 #{replay.data.id} 已入队</p>}
      </div>
      {range && (
        <Dialog
          open
          title="确认范围重放"
          busy={replay.isPending}
          onClose={() => setRange(undefined)}
          footer={
            <>
              <Button
                variant="outline"
                onClick={() => setRange(undefined)}
                disabled={replay.isPending}
              >
                取消
              </Button>
              <Button
                loading={replay.isPending}
                onClick={() =>
                  replay.mutate(range, {
                    onSuccess: ({ id }) => {
                      setRange(undefined)
                      onQueued(id)
                    },
                  })
                }
              >
                确认重放
              </Button>
            </>
          }
        >
          <p>
            将重新加工详情 #{range.fromId} 至 #{range.toId}，覆盖对应文章结果，保留采集原文。
          </p>
          {replay.error && (
            <p role="alert" className="text-destructive">
              {replay.error.message}
            </p>
          )}
        </Dialog>
      )}
    </Card>
  )
}
