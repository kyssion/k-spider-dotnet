/// <reference types="vite/client" />
import { twMerge } from 'tailwind-merge'
import { describe, expect, it } from 'vitest'
import { cn } from './cn'

describe('cn', () => {
  it('拼接普通类名', () => {
    expect(cn('px-2', 'text-sm')).toBe('px-2 text-sm')
  })

  it('忽略空值', () => {
    expect(cn('px-2', undefined, false, 'text-sm')).toBe('px-2 text-sm')
  })

  it('后者覆盖冲突的 Tailwind 类', () => {
    expect(cn('p-2', 'p-4')).toBe('p-4')
  })
})

/** 收集页面中的静态工具类，连同响应式和状态前缀一起对照。完整规则仅进入测试。 */
it('项目中工具类两两覆盖与 tailwind-merge 默认配置一致', () => {
  const sources = import.meta.glob<string>(['../**/*.tsx', '!../**/*.test.tsx'], {
    query: '?raw',
    import: 'default',
    eager: true,
  })
  const utilities = new Set<string>()
  for (const source of Object.values(sources)) {
    for (const [, value] of source.matchAll(/['"]([^'"\r\n]+)['"]/g)) {
      for (const token of value.split(/\s+/)) {
        // 不把普通文案、接口字段或项目自定义类当作 Tailwind 工具类。
        if (token && twMerge(token, token) === token) utilities.add(token)
      }
    }
  }
  expect(utilities).toContain('size-[19px]')
  const differences: string[] = []
  for (const base of utilities) {
    for (const override of utilities) {
      if (cn(base, override) !== twMerge(base, override)) differences.push(base + ' ' + override)
    }
  }
  expect(differences).toEqual([])
})
