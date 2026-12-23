import { describe, expect, it } from 'vitest'
import { scheduleSummary } from './schedule'

describe('scheduleSummary', () => {
  it('秒级间隔直接展示', () => {
    expect(scheduleSummary('{"enabled":true,"interval_seconds":45}')).toBe('每 45 秒')
  })

  it('整分钟与整小时换算为更大单位', () => {
    expect(scheduleSummary('{"enabled":true,"interval_seconds":300}')).toBe('每 5 分钟')
    expect(scheduleSummary('{"enabled":true,"interval_seconds":7200}')).toBe('每 2 小时')
  })

  it('enabled=false 展示停用', () => {
    expect(scheduleSummary('{"enabled":false,"interval_seconds":60}')).toBe('已停用')
  })

  it('缺键或非法间隔展示未知调度', () => {
    expect(scheduleSummary('null')).toBe('未知调度')
    expect(scheduleSummary('{}')).toBe('未知调度')
    expect(scheduleSummary('{"enabled":true,"interval_seconds":0}')).toBe('未知调度')
    expect(scheduleSummary('{"enabled":true,"interval_seconds":"60"}')).toBe('未知调度')
  })

  it('无效 JSON 不抛错', () => {
    expect(scheduleSummary('not-json')).toBe('无效 JSON')
  })
})

it('日历摘要原样保留表达式和时区', () => {
  expect(scheduleSummary('{"enabled":true,"cron":"0 9 * * 1-5","timezone":"Asia/Shanghai"}')).toBe(
    '0 9 * * 1-5 · Asia/Shanghai',
  )
})
