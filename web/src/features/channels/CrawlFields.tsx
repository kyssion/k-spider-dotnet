import { useState } from 'react'
import { Input } from '../../components/ui/Input'
import { Button } from '../../components/ui/Button'
import { useAdapterCatalog } from './queries'
import presets from './news-presets.json'
import { flashPreset } from './channelAdapters'
import { statsPreset, type CrawlRule, type TrackingBudget } from './crawl'

/** 同一连接须兼容两段请求，不能把不同节点的能力相加。 */
interface Target {
  source: string
  detail: string
  url: string
  host: string
}

/** 预览当前节点能力。允许离线配置，真正派发前由调度器再次校验。 */
export function ExecutionHint({ source, detail, url, host }: Target) {
  const { data, isError } = useAdapterCatalog()
  let address: URL
  try {
    address = new URL(url)
  } catch {
    return <p>填写完整入口后可查看匹配的在线节点。</p>
  }
  if (
    address.protocol !== 'https:' ||
    address.port ||
    address.username ||
    address.password ||
    address.hash
  )
    return <p>HTTPS 地址不能含凭据、片段或非标准端口。</p>
  if (isError) return <p>暂时无法读取节点能力，仍可保存配置。</p>
  if (!data) return <p>正在核对在线节点…</p>
  const ids = (code: string) =>
    data.items.find((item) => item.code === code)?.supportingNodeIds ?? []
  const lists = new Set(ids(source))
  const details = new Set(ids(detail))
  const required = [...new Set([address.hostname, host.trim().toLowerCase() || address.hostname])]
  // 在线数明确为零时无需能力明细。老目录有在线连接但缺少版本或域名时不能判定匹配结果。
  if (!data.executionNodes && data.onlineCount !== 0)
    return <p>当前目录缺少执行能力明细，无法核对节点。</p>
  const checks = (data.executionNodes ?? []).map((node) => {
    const allowed = new Set(node.allowedHosts.map((value) => value.toLowerCase()))
    const missing = [
      node.executionVersion !== 1 && '执行版本 v' + node.executionVersion + ' 不匹配',
      !lists.has(node.nodeId) && '缺列表适配器 ' + source,
      !details.has(node.nodeId) && '缺详情适配器 ' + detail,
      ...required.filter((name) => !allowed.has(name)).map((name) => '未允许 ' + name),
    ].filter(Boolean)
    return { id: node.nodeId, reason: missing.join('、') }
  })
  const count = checks.filter((node) => !node.reason).length
  return (
    <div className="space-y-1 break-all" role="status">
      <p className="font-medium">
        {count ? `${count} 个在线节点可执行` : '暂无匹配节点，可先保存，调度将等待'}
      </p>
      <p className="text-xs text-muted-foreground">所需域名 · {required.join('、')}</p>
      {data.onlineCount > checks.length && (
        <p>另有 {data.onlineCount - checks.length} 个在线节点未上报能力</p>
      )}
      {checks.length > 0 && (
        <details className="text-xs">
          <summary className="cursor-pointer text-primary">逐节点核对能力</summary>
          {checks.map(({ id, reason }) => (
            <p className="mt-2" key={id}>
              <span className="font-mono">{id}</span> · {reason || '能力匹配'}
            </p>
          ))}
          <p className="mt-2 text-muted-foreground">派发时还需检查节点余量。</p>
        </details>
      )}
      {!count && (
        <p className="text-xs text-muted-foreground">
          请核对同一 crawler 的版本、两种适配器和 Crawler:AllowedHosts。
        </p>
      )}
    </div>
  )
}

/** 专用旧渠道可保留默认执行方式，通用适配器始终需要规则。 */
interface Props extends Pick<Target, 'source' | 'detail'> {
  /** 只有点击预设方案才替换批量，其他采集字段保留人工调整。 */
  tracking?: TrackingBudget
  /** 独立列表预算仅在跳过重复时生效，其他模式不提交此字段。 */
  writeMode: string
  initial?: CrawlRule
  legacy: boolean
}

/** 采集规则随列表来源切换，切换详情格式时保留已填的列表和分页参数。 */
export function CrawlFields({ source, detail, initial, legacy, tracking, writeMode }: Props) {
  const stats = source === 'stats.zxfb.list'
  // 专用接口只允许修改投递预算与时间参数，初次手动选择时也要装入完整预设。
  const flash = flashPreset(source)
  const fixed = flash ?? [presets.wscn, presets.eastmoney].find((p) => p.source === source)
  const jsonList = !!fixed || source === 'web.json.list'
  const jsonDetail = !!fixed || detail === 'web.json.detail'
  const [enabled, setEnabled] = useState(!stats || !legacy || !!initial)
  const [preset, setPreset] = useState(0)
  const defaults: Partial<CrawlRule> | undefined =
    preset === 0 && initial ? initial : (fixed?.rule ?? (stats ? statsPreset : undefined))
  const [url, setUrl] = useState(defaults?.list_url ?? '')
  const [host, setHost] = useState(defaults?.detail_host ?? '')
  const [pages, setPages] = useState(String(defaults?.max_pages ?? 1))
  return (
    <section className="space-y-3 rounded-md border p-3" aria-label="采集规则">
      <div className="flex items-center justify-between gap-3">
        <h3 className="font-medium">采集规则</h3>
        {stats && (
          <Button
            variant="outline"
            size="sm"
            onClick={() => {
              setEnabled(true)
              setPreset(preset + 1)
              setUrl(statsPreset.list_url)
              setHost('')
              setPages('1')
            }}
          >
            填入统计局预设
          </Button>
        )}
      </div>
      {stats && (
        <label className="block">
          <input type="checkbox" checked={enabled} onChange={(e) => setEnabled(e.target.checked)} />{' '}
          自定义统计局采集规则
        </label>
      )}
      {!enabled ? (
        <p className="text-xs text-muted-foreground">沿用统计局最新发布首页和默认解析方式。</p>
      ) : (
        <div className="space-y-3" key={preset}>
          <Input
            name="list_url"
            readOnly={!!fixed}
            type="url"
            required
            label="列表入口 URL"
            value={url}
            onChange={(e) => setUrl(e.target.value)}
            placeholder="https://example.org/news/"
            hint="仅用 GET 访问公开 HTTPS 页面。请勿填写密钥。"
          />
          <Input
            name="item_path"
            readOnly={!!fixed}
            required
            label={jsonList ? '列表数组路径' : '列表条目选择器'}
            defaultValue={defaults?.item_path}
            placeholder={jsonList ? '$.result.data' : 'ul.news li'}
            hint={
              jsonList
                ? '用点分隔属性，根数组填 $，数字表示下标。'
                : '支持标签、.类名、#标识，空格表示后代。'
            }
          />
          <div className={jsonList ? '' : 'grid grid-cols-2 gap-3'}>
            <Input
              name="link_path"
              readOnly={!!fixed}
              required
              label={
                flash
                  ? '稿件地址字段'
                  : fixed
                    ? '稿件编号字段'
                    : jsonList
                      ? '详情链接字段'
                      : '条目内链接选择器'
              }
              defaultValue={defaults?.link_path}
              placeholder={jsonList ? 'url' : 'a'}
              hint={jsonList ? '相对条目取值' : '条目本身是链接时填 .'}
            />
            {!jsonList && (
              <Input
                name="link_attribute"
                label="链接属性"
                defaultValue={defaults?.link_attribute}
                placeholder="href"
              />
            )}
          </div>
          <Input
            name="detail_host"
            readOnly={!!fixed}
            label="详情域名"
            value={host}
            onChange={(e) => setHost(e.target.value)}
            placeholder="默认与列表同站"
            hint="跨站只填域名。相对地址按列表页解析。"
          />
          <Input
            name="detail_path"
            readOnly={!!fixed}
            required
            label={flash ? '快讯正文字段' : jsonDetail ? '详情正文路径' : '详情正文选择器'}
            placeholder={jsonDetail ? '$.data.content' : 'div.content'}
            defaultValue={defaults?.detail_path}
            hint={flash ? '条目原文同时存为资源和详情。' : '正文非空时保存完整详情原文。'}
          />
          <div className="grid grid-cols-2 gap-3">
            <Input
              name="max_pages"
              readOnly={!!fixed}
              label="最多页数"
              type="number"
              required
              min={1}
              max={20}
              value={pages}
              onChange={(e) => setPages(e.target.value)}
            />
            <Input
              key={tracking?.revision}
              name="batch_limit"
              readOnly={!!flash}
              type="number"
              min={1}
              max={10000}
              label="每轮批量上限"
              placeholder="沿用调度默认值"
              defaultValue={tracking?.batch ?? defaults?.batch_limit}
              hint={
                flash
                  ? '只保存列表内全文，不请求详情页。'
                  : writeMode === 'skip'
                    ? '每轮最多请求的详情数。'
                    : '列表写入和详情请求各自的上限。'
              }
            />
            {!flash && writeMode === 'skip' && (
              <Input
                key={'discovery-' + tracking?.revision}
                name="discovery_limit"
                label="列表保存上限"
                type="number"
                min={1}
                max={10000}
                placeholder="留空沿用每轮批量上限"
                defaultValue={tracking?.discovery ?? defaults?.discovery_limit}
                hint="最多保存 10000 个新链接，未请求的详情后续回填。"
              />
            )}
          </div>
          {Number(pages) > 1 && (
            <Input
              name="page_url"
              readOnly={!!flash}
              required
              label="分页地址模板"
              defaultValue={defaults?.page_url}
              placeholder="https://example.org/news/?page={page}"
              hint={
                flash === presets.glh
                  ? '第二页使用已提交的最老稿号，时间参数由节点添加。'
                  : '从第二页起替换 {page}，域名必须与列表入口一致。'
              }
            />
          )}
          <div className="grid grid-cols-2 gap-3">
            <Input
              name="timeout_seconds"
              label="请求超时（秒）"
              type="number"
              min={1}
              max={30}
              required
              defaultValue={defaults?.timeout_seconds ?? 30}
            />
            <Input
              name="interval_ms"
              label="同站间隔（毫秒）"
              type="number"
              min={1000}
              max={60000}
              required
              defaultValue={defaults?.interval_ms ?? 1000}
            />
          </div>
        </div>
      )}
      <div className="rounded-md bg-muted p-3">
        <ExecutionHint
          source={source}
          detail={detail}
          url={enabled ? url : statsPreset.list_url}
          host={enabled ? host : ''}
        />
      </div>
    </section>
  )
}
