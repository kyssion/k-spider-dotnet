import { useMemo, useState } from 'react'
import type { ChannelCategoryView, ChannelView } from '../../api/types'
import type { AdapterOption } from '../../api/endpoints/channels'
import { Button } from '../../components/ui/Button'
import { Input } from '../../components/ui/Input'
import { Select } from '../../components/ui/Select'
import { flashPreset, type adapterChoices } from './channelAdapters'
import { splitExtra } from './crawl'
import { CrawlFields } from './CrawlFields'
import { scheduleDefaults } from './schedule'
import { ScheduleFields } from './ScheduleFields'
import { applyPlan, applyPreset, initialPlan, selectSource, trackingDefaults } from './channelPlan'

/** 分类与渠道共用分类目录，当前筛选仅作为新建时的默认归属。 */
interface Fields {
  categories: ChannelCategoryView[]
  selected: number | null
}

/** 两个选择框沿用相同的路径展示，同名分类可由父级路径区分。 */
function categoryOption(category: ChannelCategoryView) {
  const { id, name, path } = category
  return (
    <option key={id} value={id}>
      {name === path ? name : name + ' · ' + path}
    </option>
  )
}

/** 当前节点与子树不作为候选父级，服务端在事务内再次校验父链。 */
export function CategoryFields({
  item,
  categories,
  selected,
}: Fields & { item?: ChannelCategoryView }) {
  return (
    <>
      <Input
        label="分类名称"
        name="name"
        required
        title="分类名称不能包含 /"
        defaultValue={item?.name}
      />
      <Select label="上级分类" name="parent" defaultValue={(item ? item.parentId : selected) ?? ''}>
        <option value="">顶级分类</option>
        {categories
          .filter((c) => !item || (c.id !== item.id && !c.path.startsWith(item.path + '/')))
          .map(categoryOption)}
      </Select>
      <Input
        label="排序值"
        type="number"
        min={-2147483648}
        max={2147483647}
        required
        name="sort"
        defaultValue={item?.sortNo ?? 0}
        hint="数值越小，排序越靠前"
      />
      <Select label="分类状态" name="status" defaultValue={item?.status ?? 'active'}>
        <option value="active">启用</option>
        <option value="disabled">停用</option>
      </Select>
      <p className="text-muted-foreground">
        修改名称或上级会同步更新下级路径。停用分类不影响渠道调度。
      </p>
    </>
  )
}

/** 历史编码可以保留，不能用自由输入绕过目录。 */
function options(adapters: AdapterOption[], legacy?: string) {
  return (
    <>
      {legacy && !adapters.some((a) => a.code === legacy) && (
        <option value={legacy}>{legacy}（原配置）</option>
      )}
      {adapters.map((a) => (
        <option key={a.code} value={a.code}>
          {a.name} · {a.code}
        </option>
      ))}
    </>
  )
}

/** 历史渠道可保留已下线的适配器。新建渠道只能从当前目录中选择。 */
type ChannelFieldsProps = Fields & {
  item?: ChannelView
  catalog: ReturnType<typeof adapterChoices>
}

/** 调度开关与渠道状态独立，退役后不提供恢复入口。 */
export function ChannelFields({ item, categories, selected, catalog }: ChannelFieldsProps) {
  const { sources, available } = catalog
  const schedule = useMemo(() => scheduleDefaults(item?.scheduleJson ?? '{}'), [item?.scheduleJson])
  // 拆分扩展字段需扫描原始 JSON 保留大整数，只在原文变化后重新拆分。
  const { rule, extra } = useMemo(() => splitExtra(item?.extraJson ?? '{}'), [item?.extraJson])
  const [plan, setPlan] = useState(() =>
    initialPlan(item, sources[0]?.code ?? '', schedule.enabled),
  )
  const { source, preset } = plan
  const { compatible, detail, required, sourceHelp, detailHelp } = catalog.pair(source, plan.detail)
  const legacy = source === item?.sourceAdapter
  const legacyDetail = legacy && item.detailAdapter !== source ? item.detailAdapter : undefined
  const flash = flashPreset(source)
  // 快讯暂时锁定跳过重复，普通渠道原有模式不随之改变。
  const writeMode = flash ? 'skip' : plan.mode
  const [status, setStatus] = useState(item?.status ?? 'paused')

  return (
    <>
      <Input label="渠道名称" name="name" required defaultValue={item?.channelName} />
      <Select
        label="所属分类"
        name="category"
        required
        defaultValue={item?.categoryId ?? selected ?? ''}
      >
        <option value="">请选择分类</option>
        {categories.map(categoryOption)}
      </Select>
      {available.length > 0 && (
        <div className="flex flex-wrap items-center gap-2">
          <span>套用采集规则</span>
          {available.map((p) => (
            <Button
              key={p.name}
              variant="outline"
              size="sm"
              onClick={() => setPlan(applyPreset(plan, p, !!item))}
            >
              {p.name}
            </Button>
          ))}
        </div>
      )}
      {flash && (
        <p className="text-sm text-muted-foreground">
          快讯每轮最多两页，整页保存原文并跳过重复。请单独确认调度。
        </p>
      )}
      {preset && !flash && (
        <div className="space-y-2 rounded-md border p-3">
          <div className="flex flex-wrap gap-2">
            <Button size="sm" variant="outline" onClick={() => setPlan(applyPlan(plan, 'sample'))}>
              单条试采
            </Button>
            <Button
              size="sm"
              variant="outline"
              onClick={() => setPlan(applyPlan(plan, 'tracking'))}
            >
              持续追新
            </Button>
          </div>
          <p className="text-xs text-muted-foreground">
            试采关闭调度，每轮覆盖首条。追新默认每轮最多保存 {trackingDefaults.discovery}{' '}
            个新链接，按排队顺序请求至多 {trackingDefaults.batch} 条详情。调度单独设置。
          </p>
        </div>
      )}
      <Select
        label="列表适配器"
        name="source"
        required
        value={source}
        onChange={(e) => setPlan(selectSource(plan, e.target.value))}
      >
        {options(sources, item?.sourceAdapter)}
      </Select>
      <Select
        label="详情适配器"
        name="detail"
        required={required}
        value={detail}
        onChange={(e) => setPlan({ ...plan, detail: e.target.value })}
      >
        {!required && <option value="">沿用列表适配器</option>}
        {options(compatible, legacyDetail)}
      </Select>
      {(sourceHelp || detailHelp) && (
        <details className="rounded-md bg-muted p-3">
          <summary className="cursor-pointer font-medium">适配器说明与配置参数</summary>
          {sourceHelp && <p className="mt-2 break-all whitespace-pre-wrap">列表 · {sourceHelp}</p>}
          {detailHelp && <p className="mt-2 break-all whitespace-pre-wrap">详情 · {detailHelp}</p>}
        </details>
      )}
      {required && (
        <CrawlFields
          key={source + ':' + (preset?.revision ?? 0)}
          source={source}
          detail={detail}
          legacy={legacy}
          writeMode={writeMode}
          tracking={preset && !flash ? plan.tracking : undefined}
          initial={preset?.rule ?? (legacy ? rule : undefined)}
        />
      )}
      <div className="grid grid-cols-2 gap-3">
        <Select
          label="写入模式"
          name="mode"
          value={writeMode}
          onChange={(event) => setPlan({ ...plan, mode: event.target.value })}
        >
          <option value="skip">跳过重复</option>
          {!flash && <option value="overwrite">覆盖</option>}
          {!flash && <option value="append">追加</option>}
        </Select>
        <Input
          type="number"
          label="保留天数"
          placeholder="永久保留"
          name="days"
          min={1}
          max={2147483647}
          defaultValue={item?.retentionDays ?? ''}
        />
      </div>
      <Select
        label="渠道状态"
        name="status"
        value={status}
        onChange={(e) => setStatus(e.target.value)}
      >
        <option value="paused">暂停</option>
        <option value="active">启用</option>
        {item && <option value="retired">退役</option>}
      </Select>
      {item?.status === 'active' && status === 'paused' && (
        <label className="block text-destructive">
          <input type="checkbox" required /> 确认暂停，正在运行的任务会继续执行
        </label>
      )}
      {status === 'retired' && (
        <label className="block text-destructive">
          <input type="checkbox" required /> 确认退役，退役后无法恢复或编辑
        </label>
      )}
      <ScheduleFields
        schedule={schedule}
        original={item?.scheduleJson}
        enabled={plan.enabled}
        onEnabledChange={(enabled) => setPlan({ ...plan, enabled })}
      />
      <label className="block space-y-1.5">
        其他扩展参数（JSON 对象）
        <textarea
          className="block w-full rounded-md border bg-background p-3 font-mono text-xs"
          rows={5}
          name="extra"
          required
          defaultValue={extra}
        />
      </label>
      <p className="text-xs text-muted-foreground">凭据只填引用名，请勿保存密钥。</p>
    </>
  )
}
