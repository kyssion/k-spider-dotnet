import type { ChannelHealth } from '../../api/endpoints/operations'
import { DataTable, TableToolbar } from '../../components/data/DataTable'
import { Pagination } from '../../components/data/Pagination'
import { Button } from '../../components/ui/Button'
import { Card } from '../../components/ui/Card'
import { Input } from '../../components/ui/Input'
import { Select } from '../../components/ui/Select'
import { filterFields } from '../../lib/listParams'
import { channelPage } from './diagnostics'
import { diagnosticColumns } from './diagnosticColumns'
import { useDiagnosticNavigation } from './useDiagnosticNavigation'

/** 诊断范围只影响渠道快照，全局告警和作业保留原有口径。 */
interface Props {
  /** 服务端一次返回的完整渠道清单。 */
  channels: ChannelHealth[]
  /** 当前告警能够明确定位的渠道。 */
  alerted: Set<number>
}

/** 渠道诊断支持从告警、任务和渠道详情进入，定时刷新不抢走阅读位置。 */
export function ChannelDiagnostics({ channels, alerted }: Props) {
  const { params, name, scope, apply } = useDiagnosticNavigation()
  const result = channelPage(channels, params, alerted)
  return (
    <section
      className="scroll-mt-4 rounded-lg"
      aria-label="渠道诊断"
      id="diagnostics"
      tabIndex={-1}
    >
      <Card>
        <TableToolbar icon="layers" label="渠道新鲜度与保留期预览" total={result.total} />
        <form
          key={JSON.stringify([name, scope])}
          className="flex flex-wrap items-end gap-3 border-t px-4 pt-4"
          onSubmit={(event) => {
            event.preventDefault()
            const values = filterFields(event.currentTarget, ['channel', 'scope'])
            apply(values.channel, values.scope)
          }}
        >
          <Input name="channel" label="渠道名称或 #编号" defaultValue={name} />
          <Select label="排查范围" name="scope" defaultValue={scope}>
            <option value="">全部渠道</option>
            <option value="attention">待核对</option>
            <option value="pending">有待回填</option>
            <option value="expired">有到期资源</option>
          </Select>
          <Button type="submit">筛选渠道</Button>
          <Button variant="outline" type="reset" onClick={() => apply('', '')}>
            清空渠道条件
          </Button>
        </form>
        <p className="px-4 py-3 text-sm text-muted-foreground">
          待核对包括渠道告警、采集异常和回填受阻。到期影响仅供预览，数据继续保留。
        </p>
        <DataTable
          ariaLabel="保留期预览"
          rows={result.items}
          rowKey={(c) => c.channelId}
          emptyTitle={channels.length ? '没有匹配的渠道' : '暂无渠道'}
          columns={diagnosticColumns}
        />
        {result.total > result.pageSize && (
          <Pagination {...result} onPageChange={(page) => apply(name, scope, page)} />
        )}
      </Card>
    </section>
  )
}
