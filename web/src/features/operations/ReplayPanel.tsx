import { useState, type FormEvent } from 'react'
import { useReplay } from './queries'
import { positiveInt } from '../../lib/listParams'
import { TableToolbar } from '../../components/data/DataTable'
import { Button } from '../../components/ui/Button'
import { Card } from '../../components/ui/Card'
import { Input } from '../../components/ui/Input'
import { Dialog } from '../../components/ui/Dialog'

type Replay = { fromId: number; toId: number; requestId: string }
const receiptKey = 'k-spider:pending-replays:v1'

/** 只恢复本页生成的 UUID 和正整数区间，缓存里的其他字段不得进入写请求。 */
function restorePending() {
  const items: Replay[] = []
  try {
    const saved = JSON.parse(sessionStorage.getItem(receiptKey) ?? '[]')
    if (!Array.isArray(saved)) throw new Error('重放记录格式错误')
    for (const entry of saved) {
      if (!entry || typeof entry !== 'object') continue
      const { fromId, toId, requestId } = entry
      if (
        Number.isSafeInteger(fromId) &&
        Number.isSafeInteger(toId) &&
        fromId > 0 &&
        fromId <= toId &&
        typeof requestId === 'string' &&
        /^[\da-f]{8}-[\da-f]{4}-4[\da-f]{3}-[89ab][\da-f]{3}-[\da-f]{12}$/i.test(requestId)
      ) {
        items.push({ fromId, toId, requestId })
      }
    }
    return { items, unavailable: false }
  } catch {
    return { items, unavailable: true }
  }
}

/** 地址携带的详情号仅用于预填，写操作始终需要用户再次核对区间。 */
export function ReplayPanel({
  initial,
  onQueued,
}: {
  initial: string
  onQueued: (id: number) => void
}) {
  const replay = useReplay()
  const [pending, setPending] = useState(restorePending)
  const [range, setRange] = useState<Replay>()
  // 已存在的作业可能已经完成，核对回执不能把它显示为重新入队。
  const [retried, setRetried] = useState(false)
  const [error, setError] = useState('')

  /** 写请求发出前同步保存。浏览器拒绝存储时，保留内存记录供当前面板安全重试。 */
  function savePending(items: Replay[]) {
    try {
      if (items.length) sessionStorage.setItem(receiptKey, JSON.stringify(items))
      else sessionStorage.removeItem(receiptKey)
      setPending({ items, unavailable: false })
    } catch {
      setPending({ items, unavailable: true })
    }
  }

  /** 对闭区间做本地校验，同时避免 JS 超大整数丢失精度。 */
  function prepare(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    replay.reset()
    const fields = new FormData(event.currentTarget)
    // 区间进入 JSON 请求，必须先验证十进制原文，再转换成能精确表示的数字。
    const fromId = positiveInt(String(fields.get('from')))
    const toId = positiveInt(String(fields.get('to')))
    if (!fromId || !toId || fromId > toId) {
      setError('请填写有效的详情编号，结束编号不能小于起始编号')
      return
    }
    setError('')
    const last = pending.items.find((item) => item.fromId === fromId && item.toId === toId)
    setRange(last ?? { fromId, toId, requestId: crypto.randomUUID() })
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
        {pending.unavailable && (
          <p role="alert">会话存储不可用，请在离开前核对作业记录，刷新可能丢失重试编号。</p>
        )}
        {pending.items.length > 0 && (
          <div className="flex flex-wrap items-center gap-2">
            <span>尚未收到回执</span>
            {pending.items.map((item) => (
              <Button
                key={item.requestId}
                size="sm"
                variant="outline"
                onClick={() => {
                  replay.reset()
                  setError('')
                  setRange(item)
                }}
              >
                核对 #{item.fromId} 至 #{item.toId}
              </Button>
            ))}
          </div>
        )}
        {error && (
          <p role="alert" className="text-destructive">
            {error}
          </p>
        )}
        {replay.data && (
          <p role="status">
            重放作业 #{replay.data.id} {retried ? '已核对，请查看当前进度' : '已入队'}
          </p>
        )}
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
                onClick={() => {
                  // 只清除本次收到回执的编号，其他区间的提交结果可能仍未知。
                  const others = pending.items.filter((item) => item.requestId !== range.requestId)
                  setRetried(pending.items.includes(range))
                  savePending([...others, range])
                  replay.mutate(range, {
                    onSuccess: ({ id }) => {
                      savePending(others)
                      setRange(undefined)
                      onQueued(id)
                    },
                  })
                }}
              >
                确认重放
              </Button>
            </>
          }
        >
          <p>
            将重新加工详情 #{range.fromId} 至 #{range.toId}，覆盖对应文章结果，保留采集原文。
          </p>
          {pending.items.includes(range) && (
            <p>将用原请求编号重试。原作业仍保留时返回原编号，已清理时会新建作业。</p>
          )}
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
