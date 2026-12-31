import {
  apiCommand,
  apiDetail,
  apiReceipt,
  apiRequest,
  apiPage,
  apiRows,
  buildQuery,
  targetId,
} from '../client'
import type { ChannelCategoryView, ChannelView, PageResponse } from '../types'

/** 渠道列表筛选；页码从 1 开始，pageSize 由后端钳制。 */
export interface ChannelListFilters {
  page: number
  pageSize: number
  /** 长整数只在查询时按原文传递，不能作为写入的关联主键。 */
  categoryId?: number | string
  status?: string
}

/**
 * 分页查询渠道。
 * @param filters 页码、页大小与可选分类/状态。
 * @returns 渠道分页结果。
 */
export function listChannels(filters: ChannelListFilters): Promise<PageResponse<ChannelView>> {
  const { page, pageSize, categoryId, status } = filters
  const query = buildQuery({ page, pageSize, categoryId, status })
  return apiPage<ChannelView>(`/api/channels${query}`)
}

/**
 * 读取单个渠道详情。
 * @param id 渠道主键。
 * @returns 渠道详情。
 */
export function getChannel(id: number): Promise<ChannelView> {
  return apiDetail<ChannelView>('/api/channels', id)
}

/**
 * 读取渠道分类树；分类变化频率低，页面可缓存更久。
 * @returns 分类树节点列表。
 */
export function listChannelCategories(): Promise<ChannelCategoryView[]> {
  return apiRows<ChannelCategoryView>('/api/channel-categories')
}

/**
 * 暂停渠道；已暂停时后端幂等返回成功。
 * @param id 渠道主键。
 * @returns 暂停成功时无响应体。
 */
export async function pauseChannel(id: number): Promise<void> {
  return apiCommand(`/api/channels/${targetId(id)}/pause`)
}

/**
 * 恢复渠道；retired 渠道会被后端拒绝。
 * @param id 渠道主键。
 * @returns 恢复成功时无响应体。
 */
export async function resumeChannel(id: number): Promise<void> {
  return apiCommand(`/api/channels/${targetId(id)}/resume`)
}

/** 目录来自 crawler_adapter，保留编码用于历史渠道回显。 */
export interface AdapterOption {
  code: string
  name: string
  type: string
  description?: string | null
}

/**
 * 获取可绑定的适配器。
 * @returns 适配器目录。
 */
export function listAdapters() {
  return apiRequest<AdapterOption[]>('/api/crawler-adapters')
}

/** 路径、主键和时间由数据库和管理服务维护。 */
export type ConfigurationWrite =
  | { resource: 'channel-categories'; id?: number; input: Omit<ChannelCategoryView, 'id' | 'path'> }
  | {
      resource: 'channels'
      id?: number
      input: Omit<ChannelView, 'id' | 'createTime' | 'updateTime'> & { expectedUpdateTime?: string }
    }
  | { resource: 'channels' | 'channel-categories'; id: number; remove: true; input?: never }

/**
 * 共用写入响应，删除必须携带主键。
 * @param change 资源、目标主键及完整输入。
 * @returns 新增时返回主键，更新或删除无内容。
 */
export async function writeConfiguration(
  change: ConfigurationWrite,
): Promise<{ id: number } | void> {
  const { resource, id, input } = change
  const path = '/api/' + resource
  // 编辑时分类关联也可能来自旧缓存。根分类允许显式空父级。
  if (change.resource === 'channels' && input) targetId(change.input.categoryId)
  if (change.resource === 'channel-categories' && input && change.input.parentId !== null)
    targetId(change.input.parentId)
  if (id === undefined && input) return apiReceipt(path, 201, 'id', input)
  return apiCommand(path + '/' + targetId(id), {
    method: 'remove' in change && change.remove ? 'DELETE' : 'PUT',
    body: JSON.stringify(input),
  })
}

/** 详情展示只带渠道引用，不随目录返回实例参数。 */
export interface AdapterItem extends AdapterOption {
  parserCode: string
  updateTime: string
  channels: Array<{ id: number; channelName: string; asSource: boolean; asDetail: boolean }>
  supportingNodeIds: string[]
}

/** 在线和已上报数量来自同一批内存快照，避免把旧节点误算作不支持。 */
export interface AdapterCatalog {
  onlineCount: number
  reportedCount: number
  items: AdapterItem[]
  /** 注册即进入负载列表，缺少能力声明时仍可排查该节点任务。 */
  nodeLoads?: Array<{ nodeId: string; runningTasks: number; maxInFlight: number; lastSeen: string }>
  executionNodes?: Array<{ nodeId: string; executionVersion: number; allowedHosts: string[] }>
}

/**
 * 读取适配器目录、渠道引用和在线支持情况。
 * @returns 包含当前节点快照的只读目录。
 */
export function getAdapterCatalog() {
  return apiRequest<AdapterCatalog>('/api/crawler-adapters/catalog')
}

/**
 * 按当前配置新建采集任务，实际执行结果须到任务页核对。
 * @param id 启用的渠道编号。
 * @returns 新任务编号。
 */
export async function runChannel(id: number) {
  return apiReceipt('/api/channels/' + targetId(id) + '/run', 202, 'taskId')
}
