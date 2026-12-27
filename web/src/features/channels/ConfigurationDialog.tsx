import { useMemo, useState, type FormEvent } from 'react'
import type { ChannelCategoryView, ChannelView } from '../../api/types'
import type { AdapterOption, ConfigurationWrite } from '../../api/endpoints/channels'
import { Button } from '../../components/ui/Button'
import { Dialog } from '../../components/ui/Dialog'
import { Input } from '../../components/ui/Input'
import { Select } from '../../components/ui/Select'
import presets from './news-presets.json'
import {
  type CrawlRule,
  type TrackingBudget,
  flashPreset,
  defaultDetail,
  splitExtra,
  mergeExtra,
} from './crawl'
import { CrawlFields } from './CrawlFields'
import { scheduleDefaults, type ScheduleDefaults } from './schedule'
import { useAdapters, useWriteConfiguration } from './queries'

/** 表单始终针对打开时的快照，刷新列表不会重置未提交字段。 */
export type Editor =
  | { kind: 'category'; item?: ChannelCategoryView; remove?: false }
  | { kind: 'channel'; item?: ChannelView; remove?: false }
  | { kind: 'category'; item: ChannelCategoryView; remove: true }
  | { kind: 'channel'; item: ChannelView; remove: true }

/** 返回新增对象主键，列表可定位到新分类。 */
interface Props {
  editor: Editor
  categories: ChannelCategoryView[]
  selected: number | null
  onClose: () => void
  onSaved: (createdId?: number) => void
}

/** 写请求只在表单通过校验后提交。冲突提示放在固定页脚，长表单也可看到。 */
export function ConfigurationDialog({ editor, categories, selected, onClose, onSaved }: Props) {
  const { item, remove, kind } = editor
  const needsCatalog = kind === 'channel' && !remove
  const adapters = useAdapters(needsCatalog)
  const mutation = useWriteConfiguration()
  const [error, setError] = useState('')
  const title = (remove ? '删除' : item ? '编辑' : '新建') + (kind === 'channel' ? '渠道' : '分类')
  // 目录由查询缓存管理，只有目录变化才重新匹配预设。表单状态变化无需逐项扫描。
  const catalog = useMemo(() => adapterChoices(adapters.data ?? []), [adapters.data])
  const blocked =
    needsCatalog && (!categories.length || !adapters.data || (!item && !catalog.sources.length))

  /** 表单错误不关闭弹层，提交期间锁定写入。 */
  function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (mutation.isPending || blocked) return
    setError('')
    try {
      const change = readChange(editor, new FormData(event.currentTarget))
      mutation.mutate(change, { onSuccess: (result) => onSaved(result?.id) })
    } catch (cause) {
      setError(cause instanceof Error ? cause.message : '请检查输入')
    }
  }
  const message = error || mutation.error?.message
  return (
    <Dialog
      open
      title={title}
      placement={remove ? 'center' : 'right'}
      busy={mutation.isPending}
      onClose={onClose}
      footer={
        <>
          {message && (
            <p role="alert" className="w-full text-destructive">
              {message}
            </p>
          )}
          <Button variant="outline" disabled={mutation.isPending} onClick={onClose}>
            取消
          </Button>
          <Button
            type="submit"
            form="configuration"
            variant={remove ? 'danger' : 'primary'}
            disabled={blocked}
            loading={mutation.isPending}
          >
            {remove ? '确认删除' : '保存'}
          </Button>
        </>
      }
    >
      <form id="configuration" onSubmit={submit}>
        <fieldset disabled={mutation.isPending} className="min-w-0 space-y-4">
          {remove ? (
            <p>
              确定删除「{editor.kind === 'channel' ? editor.item.channelName : editor.item.name}」？
              {kind === 'category'
                ? '仅可删除没有下级分类和渠道的空分类。'
                : '已有资源或任务的渠道需保留历史，可改用退役。'}
            </p>
          ) : editor.kind === 'category' ? (
            <CategoryFields item={editor.item} categories={categories} selected={selected} />
          ) : !categories.length ? (
            <p>请先新建分类，再配置渠道。</p>
          ) : adapters.isError ? (
            <p role="alert">
              {adapters.error.message}{' '}
              <Button variant="outline" onClick={() => void adapters.refetch()}>
                重试
              </Button>
            </p>
          ) : !adapters.data ? (
            <p>正在读取适配器目录…</p>
          ) : !catalog.sources.length && !item ? (
            <p>尚无可用的列表适配器。请先部署包含列表适配器的 crawler，启动后会自动登记。</p>
          ) : (
            <ChannelFields
              item={editor.item}
              selected={selected}
              categories={categories}
              catalog={catalog}
            />
          )}
        </fieldset>
      </form>
    </Dialog>
  )
}

type Fields = Pick<Props, 'categories' | 'selected'>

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
function CategoryFields({ item, categories, selected }: Fields & { item?: ChannelCategoryView }) {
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

/** 配对校验按编码查找，选择框和预设按钮仍保留各自原有顺序。 */
function adapterChoices(adapters: AdapterOption[]) {
  const sources = adapters.filter((adapter) => adapter.type === 'source')
  const details = adapters.filter((adapter) => adapter.type === 'detail')
  const sourceCodes = new Set(sources.map((adapter) => adapter.code))
  const detailCodes = new Set(details.map((adapter) => adapter.code))
  const available = Object.values(presets).filter(
    (preset) => sourceCodes.has(preset.source) && detailCodes.has(preset.detail),
  )
  return { sources, details, available }
}

/** 历史渠道可保留已下线的适配器。新建渠道只能从当前目录中选择。 */
type ChannelFieldsProps = Fields & {
  item?: ChannelView
  catalog: ReturnType<typeof adapterChoices>
}

// 新建预设和手动切换到持续追新使用相同预算，提示文字也从这里取值。
const trackingDefaults = { batch: 20, discovery: 10000 }

/** 调度开关与渠道状态独立，退役后不提供恢复入口。 */
function ChannelFields({ item, categories, selected, catalog }: ChannelFieldsProps) {
  const { sources, details, available } = catalog
  const schedule = useMemo(() => scheduleDefaults(item?.scheduleJson ?? '{}'), [item?.scheduleJson])
  // 拆分扩展字段需扫描原始 JSON 保留大整数，只在原文变化后重新拆分。
  const { rule, extra } = useMemo(() => splitExtra(item?.extraJson ?? '{}'), [item?.extraJson])
  // 允许连续套用相同适配器的预设，每次只替换采集规则，保留独立的扩展字段。
  const [preset, setPreset] = useState<{ rule: CrawlRule; revision: number }>()
  // 已有配置只在用户选择方案时改变，新建新闻渠道默认追新。
  const [mode, setMode] = useState(item?.writeMode ?? 'overwrite')
  const [tracking, setTracking] = useState<TrackingBudget>()
  const [enabled, setEnabled] = useState(schedule.enabled)
  const [status, setStatus] = useState(item?.status ?? 'paused')
  const [source, setSource] = useState(item?.sourceAdapter ?? sources[0]?.code ?? '')
  // 同码表示沿用列表适配器，表单用空选项表示，提交时再还原原编码。
  const legacyDetail = item?.detailAdapter !== item?.sourceAdapter ? item?.detailAdapter : undefined
  const preferred = defaultDetail(source)
  const [detail, setDetail] = useState(item ? (legacyDetail ?? '') : preferred)
  const flash = flashPreset(source)
  const writeMode = flash ? 'skip' : mode
  // 通用列表可配两种详情，专用来源只能使用登记的配对。旧渠道无配对规则时保留完整目录。
  const generic = source === 'web.html.list' || source === 'web.json.list'
  const compatible = preferred
    ? details.filter((adapter) =>
        generic
          ? adapter.code === 'web.html.detail' || adapter.code === 'web.json.detail'
          : adapter.code === preferred,
      )
    : details
  const sourceHelp = sources.find((option) => option.code === source)?.description
  const detailHelp = details.find((option) => option.code === detail)?.description

  /** 只重置批量输入。试采关闭自动调度，切回追新仍需用户主动开启。 */
  function applyPlan(plan: 'sample' | 'tracking') {
    const sample = plan === 'sample'
    if (sample) setEnabled(false)
    setMode(sample ? 'overwrite' : 'skip')
    setTracking((current) => ({
      ...(sample ? { batch: 1 } : trackingDefaults),
      revision: (current?.revision ?? 0) + 1,
    }))
  }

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
              type="button"
              variant="outline"
              size="sm"
              onClick={() => {
                if (!item) applyPlan('tracking')
                setSource(p.source)
                setDetail(p.detail)
                setPreset((current) => ({ rule: p.rule, revision: (current?.revision ?? 0) + 1 }))
              }}
            >
              {p.name}
            </Button>
          ))}
        </div>
      )}
      {flash && (
        <p className="text-sm text-muted-foreground">
          快讯每轮最多两页，跳过重复稿件，整页保存原文。请单独确认调度。
        </p>
      )}
      {preset && !flash && (
        <div className="space-y-2 rounded-md border p-3">
          <div className="flex flex-wrap gap-2">
            <Button type="button" size="sm" variant="outline" onClick={() => applyPlan('sample')}>
              单条试采
            </Button>
            <Button type="button" size="sm" variant="outline" onClick={() => applyPlan('tracking')}>
              持续追新
            </Button>
          </div>
          <p className="text-xs text-muted-foreground">
            试采会关闭自动调度，每轮覆盖首条。持续追新默认每轮最多保存 {trackingDefaults.discovery}{' '}
            个新链接， 按等待顺序请求 {trackingDefaults.batch}{' '}
            条详情。请按来源频率调整上限并单独确认调度。
          </p>
        </div>
      )}
      <Select
        label="列表适配器"
        name="source"
        required
        value={source}
        onChange={(e) => {
          setPreset(undefined)
          setSource(e.target.value)
          setDetail(defaultDetail(e.target.value))
        }}
      >
        {options(sources, item?.sourceAdapter)}
      </Select>
      <Select
        label="详情适配器"
        name="detail"
        required={!!preferred}
        value={detail}
        onChange={(e) => setDetail(e.target.value)}
      >
        {!preferred && <option value="">沿用列表适配器</option>}
        {options(compatible, source === item?.sourceAdapter ? legacyDetail : undefined)}
      </Select>
      {(sourceHelp || detailHelp) && (
        <details className="rounded-md bg-muted p-3">
          <summary className="cursor-pointer font-medium">适配器说明与配置参数</summary>
          {sourceHelp && <p className="mt-2 break-all whitespace-pre-wrap">列表 · {sourceHelp}</p>}
          {detailHelp && <p className="mt-2 break-all whitespace-pre-wrap">详情 · {detailHelp}</p>}
        </details>
      )}
      {preferred && (
        <CrawlFields
          key={source + ':' + (preset?.revision ?? 0)}
          source={source}
          detail={detail}
          legacy={source === item?.sourceAdapter}
          writeMode={writeMode}
          tracking={preset && !flash ? tracking : undefined}
          initial={preset?.rule ?? (source === item?.sourceAdapter ? rule : undefined)}
        />
      )}
      <div className="grid grid-cols-2 gap-3">
        <Select
          label="写入模式"
          name="mode"
          value={writeMode}
          onChange={(event) => setMode(event.target.value)}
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
        enabled={enabled}
        onEnabledChange={setEnabled}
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
      <p className="text-xs text-muted-foreground">凭据只填写引用名，请勿在扩展参数中保存密钥。</p>
    </>
  )
}

/** 启用开关由父表单管理，单条试采可关闭调度。切换方式只改变当前可提交的字段。 */
interface ScheduleFieldsProps {
  schedule: ScheduleDefaults
  /** 未知配置需要展示原文，供操作者确认是否覆盖。 */
  original?: string
  enabled: boolean
  onEnabledChange: (enabled: boolean) => void
}

/** 日历和固定间隔互斥，隐藏的输入不进入 FormData。 */
function ScheduleFields({ schedule, original, enabled, onEnabledChange }: ScheduleFieldsProps) {
  const [calendar, setCalendar] = useState(schedule.cron !== undefined)
  return (
    <>
      {schedule.requiresConfirmation && (
        <label className="block break-all text-destructive">
          <input type="checkbox" required /> 确认替换无法识别的调度配置 {original}
        </label>
      )}
      <label className="block">
        <input
          type="checkbox"
          name="enabled"
          checked={enabled}
          onChange={(e) => onEnabledChange(e.target.checked)}
        />{' '}
        启用定时调度
      </label>
      <Select
        label="调度方式"
        value={calendar ? 'cron' : 'interval'}
        onChange={(e) => setCalendar(e.target.value === 'cron')}
      >
        <option value="interval">固定间隔</option>
        <option value="cron">日历调度</option>
      </Select>
      {calendar ? (
        <>
          <Input
            label="五段 cron"
            name="cron"
            required
            maxLength={256}
            defaultValue={schedule.cron}
            placeholder="0 9 * * 1-5"
            hint="分 时 日 月 星期，例如工作日 9 点为 0 9 * * 1-5。漏跑合并为一次。"
          />
          <Input
            label="IANA 时区"
            name="timezone"
            required
            defaultValue={schedule.timezone ?? 'Asia/Shanghai'}
          />
        </>
      ) : (
        <Input
          type="number"
          label="调度间隔（秒）"
          name="interval"
          min={1}
          max={2147483647}
          required={enabled}
          defaultValue={schedule.interval}
          hint="渠道启用且开启调度后才会定时建单"
        />
      )}
    </>
  )
}

/** 保留扩展 JSON 原文，防止大整数经过 JavaScript 序列化后失真。 */
function readChange(editor: Editor, data: FormData): ConfigurationWrite {
  const id = editor.item?.id
  if (editor.remove)
    return {
      resource: editor.kind === 'category' ? 'channel-categories' : 'channels',
      id: editor.item.id,
      remove: true,
    }
  const field = (key: string) => String(data.get(key) ?? '').trim()
  const name = field('name')
  const status = field('status')
  if (!name) throw new Error('名称不能为空')
  if (editor.kind === 'category' && name.includes('/')) throw new Error('分类名称不能包含 /')
  if (editor.kind === 'category')
    return {
      resource: 'channel-categories',
      id,
      input: {
        name,
        status,
        parentId: Number(field('parent')) || null,
        sortNo: Number(field('sort')),
      },
    }
  const extraJson = mergeExtra(field('extra'), data)
  const scheduleJson = JSON.stringify({
    enabled: data.has('enabled'),
    ...(data.has('cron')
      ? { cron: field('cron'), timezone: field('timezone') }
      : { interval_seconds: Number(field('interval')) || undefined }),
  })
  return {
    resource: 'channels',
    id,
    input: {
      // 使用打开窗口时的原始时间串，经过 Date 转换会丢失 PostgreSQL 微秒精度。
      expectedUpdateTime: editor.item?.updateTime,
      channelName: name,
      status,
      categoryId: Number(field('category')),
      sourceAdapter: field('source'),
      detailAdapter: field('detail') || field('source'),
      writeMode: field('mode'),
      retentionDays: Number(field('days')) || null,
      scheduleJson,
      extraJson,
    },
  }
}
