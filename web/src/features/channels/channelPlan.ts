import type { ChannelView } from '../../api/types'
import type { adapterChoices } from './channelAdapters'
import type { CrawlRule, TrackingBudget } from './crawl'

type Preset = ReturnType<typeof adapterChoices>['available'][number]

/** 仅管理联动字段。未手选详情时跟随目录，空串表示历史渠道沿用列表编码。 */
export interface ChannelPlan {
  source: string
  detail?: string
  mode: string
  enabled: boolean
  /** 预设重建整套规则，方案切换只重建预算。重复点击同一按钮时各自递增。 */
  preset?: { rule: CrawlRule; revision: number }
  tracking?: TrackingBudget
}

/** 新建预设和手动追新共用预算，界面提示也按此显示。 */
export const trackingDefaults = { batch: 20, discovery: 10000 }

/** 打开时读取原有模式与调度。历史同码在选择框中以空串表示，提交时再还原。 */
export function initialPlan(
  item: ChannelView | undefined,
  source: string,
  enabled: boolean,
): ChannelPlan {
  return {
    source: item?.sourceAdapter ?? source,
    detail: item && (item.detailAdapter === item.sourceAdapter ? '' : item.detailAdapter),
    mode: item?.writeMode ?? 'overwrite',
    enabled,
  }
}

/** 手动选列表后重新匹配详情，不沿用上个预设的字段。 */
export function selectSource(plan: ChannelPlan, source: string): ChannelPlan {
  return { ...plan, source, detail: undefined, preset: undefined }
}

/** 试采关闭调度，切回追新仍需用户主动开启。 */
export function applyPlan(plan: ChannelPlan, choice: 'sample' | 'tracking'): ChannelPlan {
  const sample = choice === 'sample'
  return {
    ...plan,
    enabled: !sample && plan.enabled,
    mode: sample ? 'overwrite' : 'skip',
    tracking: {
      ...(sample ? { batch: 1 } : trackingDefaults),
      revision: (plan.tracking?.revision ?? 0) + 1,
    },
  }
}

/** 仅新建时默认追新，编辑时保留原模式和已选方案。 */
export function applyPreset(plan: ChannelPlan, next: Preset, editing: boolean): ChannelPlan {
  return {
    ...(editing ? plan : applyPlan(plan, 'tracking')),
    source: next.source,
    detail: next.detail,
    preset: { rule: next.rule, revision: (plan.preset?.revision ?? 0) + 1 },
  }
}
