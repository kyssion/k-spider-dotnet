import { apiRequest, buildQuery } from '../client'
import type { PageResponse } from '../types'

/** 资源按创建时间查询，起点包含、终点排除。 */
export interface SourceFilters {
  page: number
  pageSize: number
  categoryId?: number
  channelId?: number
  from?: string
  to?: string
  execStatus?: string
  dataStatus?: string
  recordKey?: string
  adapter?: string
  hasDetail?: boolean
}

/** 两级列表均只携带元信息，按需读取原始字节。 */
export interface RawItem {
  id: number
  recordKey: string
  adapter: string
  dataStatus: string
  execStatus: string
  rawSize: number
  createTime: string
  updateTime: string
}

export interface SourceItem extends RawItem {
  channelId: number
  channelName: string
  detailCount: number
}

export interface DetailItem extends RawItem {
  sourceId: number
  fetchUrl: string
}

export interface Payload {
  rawEncoding: 'base64'
  rawBase64: string
}

/**
 * 读取资源列表，不预取载荷。
 * @param filters 已提交的筛选与分页。
 * @returns 资源摘要页。
 */
export function listSources(filters: SourceFilters) {
  return apiRequest<PageResponse<SourceItem>>('/api/raw-data/sources' + buildQuery({ ...filters }))
}

/**
 * 按资源读取详情目录。
 * @param id 资源主键。
 * @param page 页码。
 * @returns 详情摘要页。
 */
export function listDetails(id: number, page: number) {
  return apiRequest<PageResponse<DetailItem>>(
    '/api/raw-data/sources/' + id + '/details' + buildQuery({ page, pageSize: 20 }),
  )
}

/**
 * 仅在阅读时传输载荷，离开时取消未完成的请求。
 * @param kind 所读数据类型。
 * @param id 对应主键。
 * @param signal 取消信号。
 * @returns 带有来源信息的完整记录。
 */
export function readRaw(kind: 'sources' | 'details', id: number, signal: AbortSignal) {
  return apiRequest<(SourceItem | DetailItem) & Payload>('/api/raw-data/' + kind + '/' + id, {
    signal,
  })
}
