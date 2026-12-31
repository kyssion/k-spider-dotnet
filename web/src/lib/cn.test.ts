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

  it('条件类名与嵌套数组按传入顺序参与覆盖', () => {
    expect(cn('px-2', [false, 'text-sm', [null, 'px-4']], undefined, 'md:px-6')).toBe(
      'text-sm px-4 md:px-6',
    )
  })

  it.each([
    'text-primary text-[13px] text-[color:var(--accent)]',
    'text-2xl text-[1.5rem] text-[clamp(1rem,3vw,2rem)]',
    'border-0 border-[2px] border-[color:var(--accent)]',
    'md:flex-1 md:flex-auto flex-2',
  ])('同前缀的长度、颜色与布局保持默认覆盖顺序 %s', (classes) => {
    expect(cn(classes)).toBe(twMerge(classes))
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
