import { defineConfig } from 'vite'
import react from '@vitejs/plugin-react'
import tailwindcss from '@tailwindcss/vite'

// 开发期 /api 代理到本地 k-spider-admin ( 5094 , 见 launchSettings ) ; 生产同源无需代理
export default defineConfig({
  plugins: [react(), tailwindcss()],
  // 三个数据页面共用原文阅读器和加工查询，将专用 API 一并放入延迟块，合并延迟块减少重复导入与压缩字典开销。
  build: {
    // 支持的浏览器原生处理模块预加载，保留动态导入及 Vite 的依赖加载。
    modulePreload: { polyfill: false },
    target: 'es2022',
    // 两轮压缩兼顾构建耗时和全包大小，保留 API 属性与标准 JS 求值语义。
    minify: 'terser',
    terserOptions: {
      ecma: 2022,
      module: true,
      // 当前入口保留单次调用的函数边界可缩小 gzip 体积，同源对照见 web.md。
      compress: { passes: 2, reduce_funcs: false },
      format: { comments: false },
    },
    rollupOptions: {
      output: {
        onlyExplicitManualChunks: true,
        manualChunks(id) {
          if (
            // 仅原文浏览页使用的刷新状态查询随数据页面加载，避免额外的微小分包。
            id.includes('/react-query/build/modern/useIsFetching.') ||
            /\/src\/(pages\/(Articles|Operations|RawData)Page|(api\/endpoints|features)\/(operations|raw-data)\b)/.test(
              id,
            )
          )
            return 'data-pages'
        },
      },
    },
  },
  server: {
    port: 5173,
    proxy: {
      '/api': 'http://localhost:5094',
    },
  },
})
