import { readFileSync, readdirSync } from 'node:fs'
import { dirname, join, relative } from 'node:path'
import { fileURLToPath } from 'node:url'
import { gzipSync } from 'node:zlib'

const here = dirname(fileURLToPath(import.meta.url))
const webRoot = dirname(here)
const distAssets = join(webRoot, 'dist', 'assets')
const budget = JSON.parse(readFileSync(join(webRoot, 'bundle-budget.json'), 'utf8'))

let files
try {
  files = readdirSync(distAssets, { recursive: true, withFileTypes: true })
    .filter((entry) => entry.isFile())
    .map((entry) => relative(distAssets, join(entry.parentPath, entry.name)).replaceAll('\\', '/'))
} catch {
  console.error('✖ 未找到 dist/assets，请先运行 pnpm build')
  process.exit(1)
}

// 入口用构建后的 HTML 识别。所有延迟块仍计入原预算，避免分包后漏检。
const html = readFileSync(join(webRoot, 'dist/index.html'), 'utf8')
const sum = (extension) =>
  files
    .filter((file) => file.endsWith(extension))
    .map((file) => {
      const content = readFileSync(join(distAssets, file))
      const gzip = gzipSync(content).length
      console.log('  %s %s gzip %d B', html.includes(file) ? '入口引用' : '其他资源', file, gzip)
      return { raw: content.length, gzip }
    })
    .reduce((total, size) => ({ raw: total.raw + size.raw, gzip: total.gzip + size.gzip }), {
      raw: 0,
      gzip: 0,
    })

const assets = [
  { name: 'JS', key: 'js', extension: '.js' },
  { name: 'CSS', key: 'css', extension: '.css' },
]

let failed = false
console.log('全包体积')
for (const asset of assets) {
  const size = sum(asset.extension)
  const limit = budget[asset.key]
  const withinBudget = size.raw <= limit.raw && size.gzip <= limit.gzip
  if (!withinBudget) failed = true
  console.log(
    `  ${asset.name} 原始 ${(size.raw / 1000).toFixed(2)} kB / gzip ${(size.gzip / 1000).toFixed(2)} kB，` +
      `预算 ${(limit.raw / 1000).toFixed(2)} / ${(limit.gzip / 1000).toFixed(2)} kB ${withinBudget ? '✔' : '✖'}`,
  )
}

if (failed) {
  console.error('✖ 全包体积超出预算。调高预算必须在提交说明中给出理由。')
  process.exit(1)
}

console.log('✔ 全包体积在预算内')

// 可选的冷启动测量不改变门禁口径。隔离每个路由的缓存，拦截所有网络，仅返回实际构建产物。
if (process.argv.includes('--routes')) {
  const { chromium } = await import('@playwright/test')
  const browser = await chromium.launch()
  const origin = 'http://127.0.0.1:3000'
  const paths = [
    '/',
    '/adapters',
    '/channels',
    '/channels/1',
    '/raw-data',
    '/raw-data/sources/1',
    '/articles',
    '/operations',
    '/tasks',
    '/nodes',
  ]
  try {
    for (const path of paths) {
      const page = await browser.newPage({ serviceWorkers: 'block' })
      const loaded = new Set()
      const failures = []
      page.on('pageerror', (error) => failures.push(error.message))
      await page.route('**/*', (route) => {
        const request = route.request()
        const url = new URL(request.url())
        if (url.origin !== origin) return route.abort()
        if (request.resourceType() === 'document')
          return route.fulfill({ body: html, contentType: 'text/html' })
        if (url.pathname.startsWith('/api/')) return route.fulfill({ status: 503, json: {} })
        const file = url.pathname.slice('/assets/'.length)
        if (url.pathname.startsWith('/assets/') && files.includes(file)) {
          loaded.add(file)
          return route.fulfill({ path: join(distAssets, file) })
        }
        if (['stylesheet', 'script'].includes(request.resourceType())) failures.push(url.pathname)
        return route.abort()
      })
      // 必须观察到业务请求，避免把仅有 HTML 的失败页面计作路由加载成功。
      await Promise.all([
        page.waitForRequest((request) => request.url().startsWith(origin + '/api/'), {
          timeout: 5000,
        }),
        page.goto(origin + path, { waitUntil: 'networkidle' }),
      ])
      if (failures.length) throw Error(path + ' 加载失败 ' + failures.join(', '))
      const sizes = assets.map(({ name, extension }) => {
        const total = [...loaded]
          .filter((file) => file.endsWith(extension))
          .reduce((bytes, file) => bytes + gzipSync(readFileSync(join(distAssets, file))).length, 0)
        if (!total) throw Error(path + ' 未加载 ' + name)
        return name + ' gzip ' + total + ' B'
      })
      console.log(path, ...sizes)
      await page.close()
    }
  } finally {
    await browser.close()
  }
}
