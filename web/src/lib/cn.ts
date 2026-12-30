import { clsx, type ClassValue } from 'clsx'
import { createTailwindMerge } from 'tailwind-merge'

// 仅匹配控制台用到的数值、字号和长度，避免将整套图像、阴影和渐变校验器打入入口。
const anyValue = () => true
const numeric = (value: string) => /^\d+(?:\.\d+)?$/.test(value)
const fontSize = (value: string) => /^(?:\d*(?:xs|xl)|sm|md|lg)$/.test(value)
// text 和 border 同时用于长度与颜色，任意颜色不能覆盖字号或边框宽度。
const lengthValue = (value: string) =>
  /^\[(?:length:.+|(?:\d*\.)?\d+(?:px|r?em|%|vw|vh)|0|(?:clamp|min|max|calc)\(.+\))\]$/.test(value)

/**
 * 只为本项目组件允许覆盖的样式建立冲突组。修饰符、类名拆分和缓存仍交给 tailwind-merge。
 * 新增同前缀不同属性时需拆组，并在 cn.test.ts 中与完整规则对照。
 */
const merge = createTailwindMerge(() => ({
  cacheSize: 500,
  theme: {},
  classGroups: {
    // 只有单一含义的前缀可共用通配规则，精确匹配的独立工具类单列。
    ...Object.fromEntries(
      '@container outline truncate underline divide-x divide-y border-x border-y border-t border-r border-b border-l'
        .split(' ')
        .map((name) => [name, [name]]),
    ),
    ...Object.fromEntries(
      'w h size min-w max-w min-h max-h grid-cols gap gap-x gap-y p px py pt pb pl pr m mx my mt mb ml mr items leading whitespace opacity cursor shrink scroll-mt overflow overflow-x overflow-y inset inset-y inset-x top right bottom left space-y place-items pointer-events scale rotate animate tracking appearance justify-items wrap break'
        .split(' ')
        .map((prefix) => [prefix, [{ [prefix]: [anyValue] }]]),
    ),
    display: ['block', 'inline', 'inline-block', 'flex', 'inline-flex', 'grid', 'hidden'],
    position: ['absolute', 'fixed', 'sticky', 'relative', 'static'],
    transition: ['transition', { transition: [anyValue] }],
    flex: [{ flex: ['none', 'auto', 'initial', numeric] }],
    direction: ['flex-row', 'flex-col', 'flex-row-reverse', 'flex-col-reverse'],
    flexWrap: ['flex-wrap', 'flex-nowrap', 'flex-wrap-reverse'],
    justify: [
      { justify: ['start', 'end', 'center', 'between', 'around', 'evenly', 'normal', 'stretch'] },
    ],
    radius: ['rounded', { rounded: [anyValue] }],
    // 对齐、字号与前景色共享 text 前缀，边框宽度和颜色也必须能同时生效。
    align: [{ text: ['left', 'center', 'right', 'justify', 'start', 'end'] }],
    fontSize: [{ text: ['base', fontSize, lengthValue] }],
    color: [{ text: [anyValue] }],
    weight: [
      {
        font: [
          'thin',
          'extralight',
          'light',
          'normal',
          'medium',
          'semibold',
          'bold',
          'extrabold',
          'black',
        ],
      },
    ],
    family: ['font-mono', 'font-sans', 'font-serif'],
    background: [{ bg: [anyValue] }],
    border: ['border', { border: [numeric, lengthValue] }],
    borderColor: [{ border: [anyValue] }],
  },
  // 后写的复合属性能替代单向属性，反过来必须保留未被覆盖的方向。
  conflictingClassGroups: {
    inset: ['inset-x', 'inset-y', 'top', 'right', 'bottom', 'left'],
    'inset-x': ['left', 'right'],
    'inset-y': ['top', 'bottom'],
    flex: ['shrink'],
    border: ['border-x', 'border-y', 'border-t', 'border-b', 'border-l', 'border-r'],
    'border-x': ['border-l', 'border-r'],
    'border-y': ['border-t', 'border-b'],
    size: ['w', 'h'],
    gap: ['gap-x', 'gap-y'],
    p: ['px', 'py', 'pt', 'pb', 'pl', 'pr'],
    px: ['pl', 'pr'],
    py: ['pt', 'pb'],
    m: ['mx', 'my', 'mt', 'mb', 'ml', 'mr'],
    mx: ['ml', 'mr'],
    my: ['mt', 'mb'],
    overflow: ['overflow-x', 'overflow-y'],
    fontSize: ['leading'],
  },
  conflictingClassGroupModifiers: {},
  orderSensitiveModifiers: [
    'before',
    'after',
    'placeholder',
    'first-letter',
    'first-line',
    '*',
    '**',
  ],
}))

/**
 * 合并组件默认样式和调用方传入的条件类名。
 * @param inputs 按优先级从低到高排列的类名和条件值。
 * @returns 消除相同修饰符下冲突样式后的 className。
 */
export function cn(...inputs: ClassValue[]): string {
  return merge(clsx(inputs))
}
