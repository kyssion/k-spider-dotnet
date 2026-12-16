import { Link } from 'react-router-dom'
import { Icon } from '../components/ui/Icon'
import { Card } from '../components/ui/Card'

/** 404 页；路由未命中时使用，不依赖登录态。 */
export function NotFoundPage() {
  return (
    <main className="grid min-h-screen place-items-center p-6">
      <Card className="w-full max-w-md p-10 text-center">
        <img src="/kspider.svg" alt="KSpider" className="mx-auto size-12" />
        <p className="mt-4 text-6xl font-bold text-primary">404</p>
        <h1 className="mt-4 text-xl font-semibold">页面不存在</h1>
        <p className="mt-1 text-sm text-muted-foreground">链接可能已失效，或页面尚未开放。</p>
        <Link
          className="mt-6 inline-flex h-9 items-center justify-center gap-2 rounded-md bg-action px-4 text-sm font-medium text-primary-foreground hover:brightness-110"
          to="/"
        >
          <Icon name="arrow-left" />
          返回总览
        </Link>
      </Card>
    </main>
  )
}
