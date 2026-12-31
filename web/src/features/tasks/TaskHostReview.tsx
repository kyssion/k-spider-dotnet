import { useQuery } from '@tanstack/react-query'
import { getOperations } from '../../api/endpoints/monitoring'
import { TableTime } from '../../components/data/DataTable'
import { Button } from '../../components/ui/Button'
import { queryKeys } from '../../lib/query-keys'

/** 仅提取 v1 快照的第一页主机。渠道可能已换源，不能用当前配置兜底。 */
function listHost(json: string) {
  try {
    const execution = JSON.parse(json)?.execution
    if (execution?.version !== 1) return
    // 旧快照未携带规则时，v1 采集器访问固定主机。新建渠道的表单预设随时可能变化。
    if (
      (execution.crawl === undefined || execution.crawl === null) &&
      execution.source_adapter === 'stats.zxfb.list'
    )
      return 'www.stats.gov.cn'
    const url = execution.crawl?.list_url
    if (typeof url !== 'string') return
    const address = new URL(url)
    if (
      address.protocol === 'https:' &&
      !address.username &&
      !address.password &&
      !address.port &&
      !address.hash
    )
      return address.hostname
  } catch {
    // 无法核实来源时不关联任何主机，任务包仍可原样核对。
  }
}

/**
 * 手动核对只读快照。与运行保障共用缓存，但在本次打开后核对之前不显示旧结论。
 * @param props 失败任务的冻结数据。
 * @param props.json 创建时保存的任务包。
 * @returns 主机等待状态，无法确认主机时省略该入口。
 */
export function TaskHostReview({ json }: { json: string }) {
  const host = listHost(json)
  // 只在用户主动核对时请求快照，打开任务无需加载数据页或扫描所有渠道。
  const query = useQuery({
    queryKey: queryKeys.operations,
    queryFn: getOperations,
    enabled: false,
    retry: false,
  })
  if (!host) return null
  const waits = query.data?.hostWaits
  const wait = waits?.find((item) => item.host.toLowerCase() === host)
  return (
    <div className="space-y-2 rounded-md bg-muted p-3 text-[13px]">
      <div className="flex flex-wrap items-center justify-between gap-2">
        <span className="break-all">快照列表主机 · {host}</span>
        <Button
          variant="outline"
          size="sm"
          loading={query.isFetching}
          onClick={() => void query.refetch()}
        >
          核对主机等待
        </Button>
      </div>
      {query.isFetching ? (
        <p>正在核对…</p>
      ) : (
        query.isFetchedAfterMount && (
          <div role="status">
            {query.isError ? (
              '核对失败，请重新读取主机状态'
            ) : !waits ? (
              '当前监控未提供主机等待明细'
            ) : !wait ? (
              '本次未报告该主机等待，派发时仍须核对请求许可。'
            ) : wait.reviewId ? (
              '许可释放待核对，请在运行保障确认原请求已结束。'
            ) : wait.cooldownUntil ? (
              <>
                <p>
                  冷却至 <TableTime value={wait.cooldownUntil} absolute /> · {wait.reason}
                </p>
                <p>
                  冷却期间仅追新任务可因可执行的异域回填而自动重派。等待不扣次数，整轮时限继续计算。
                </p>
              </>
            ) : (
              '等待状态不完整，请在运行保障核对'
            )}
          </div>
        )
      )}
    </div>
  )
}
