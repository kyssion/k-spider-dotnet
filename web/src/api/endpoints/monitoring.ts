import { apiRequest } from '../client'
import type { Operations } from './operations'

/** 读取保留期影响和告警，不触发任何治理写操作。
 * @returns 监控与保留期快照。
 */
export function getOperations() {
  return apiRequest<Operations>('/api/operations')
}
