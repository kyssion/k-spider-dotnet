#!/usr/bin/env bash
# 在私有 PostgreSQL 和回环端口演练本机平台包。拒绝接收现成连接串或部署目录作为写入目标。
set -euo pipefail
umask 077
[[ ( $# == 1 || ( $# == 2 && "$2" == --news ) ) && "$1" == /* && -f "$1/READY" ]] || { echo '用法：rehearse-release.sh 本机自包含包绝对路径 [--news]'  >&2; exit 2; }
cd "$(dirname "$0")/.."
for tool in pg_ctl initdb psql pg_dump pg_restore createdb node dotnet pnpm curl; do
  command -v "$tool" >/dev/null || { echo "缺少工具 $tool" >&2; exit 2; }
done

# 本机完整演练始终执行解决方案 Live 和真实浏览器测试。
storage_tests() {
  K_SPIDER_LIVE_PACKAGE="$pkg" dotnet test k-spider-dotnet.sln -c Release --filter 'TestCategory=Live' -v minimal
}
console_tests() {
  K_SPIDER_REHEARSAL_ARTICLES=1 pnpm --dir web test:e2e:live
}
reserve_ports() {
# 同时申请两枚端口，避免两次随机分配得到同一值。
read -r rest grpc < <(node -e '
  const net = require("node:net"), a = net.createServer(), b = net.createServer()
  a.listen(0,"127.0.0.1",()=>b.listen(0,"127.0.0.1",()=>{
    console.log(a.address().port,b.address().port)
    a.close()
    b.close()
  }))')
}
probe_ready() {
  node -e '
      const get = async path => {
        const res = await fetch(process.env.LIVE_BASE_URL+path,{signal:AbortSignal.timeout(2000)})
        if (!res.ok) throw Error(path)
        return path==="/api/health" ? res.text() : res.json()
      }
      Promise.all([get("/api/health"),get("/api/operations"),get("/api/articles"),get("/api/nodes"),
        get("/api/raw-data/sources"),get("/api/detail-faults"),get("/api/article-faults"),get("/api/article-jobs/history")])
        .then(([,ops,articles])=>{
          const current=articles.items.filter(a=>a.inputState==="current" && a.status==="success")
          if(ops.onlineNodes!==1 || ops.detailFaults!==0 || !ops.lastCycleAt || current.length!==3 ||
             !current.some(a=>a.title.includes("吴清主席")) || !current.some(a=>a.title.includes("四箭齐发")))
            throw Error("node_cycle_articles")
        }).catch(e=>{console.log("未就绪",e.message.startsWith("/") || e.message==="node_cycle_articles" ? e.message : "connection");process.exitCode=1})'
}
previous_package=''
source scripts/lib/rehearsal.sh
# 只有显式授权的人工演练才连接外站。仍用本次创建的库，不读取部署环境的连接串或域名覆盖。
if [[ ${2:-} == --news ]]; then
  stage 四站单条试采
  run_role admin & admin=$!
  run_role crawler --Crawler:AllowedHosts:0=feed.mix.sina.com.cn --Crawler:AllowedHosts:1=finance.sina.com.cn \
    --Crawler:AllowedHosts:2=www.nbd.com.cn --Crawler:AllowedHosts:3=www.csrc.gov.cn \
    --Crawler:AllowedHosts:4=news.10jqka.com.cn & crawler=$!
  run_role process --watch 2 --limit 10 & process=$!
  ready
  node scripts/check-news.mjs
fi
