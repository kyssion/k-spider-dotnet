#!/usr/bin/env bash
# 在私有 PostgreSQL 和回环端口演练本机平台包。拒绝接收现成连接串或部署目录作为写入目标。
set -euo pipefail
umask 077
[[ $# == 1 && "$1" == /* && -f "$1/READY" ]] || { echo '用法：rehearse-release.sh 本机自包含包绝对路径' >&2; exit 2; }
cd "$(dirname "$0")/.."
for tool in pg_ctl initdb psql pg_dump pg_restore createdb node dotnet pnpm; do
  command -v "$tool" >/dev/null || { echo "缺少工具 $tool" >&2; exit 2; }
done
work=$(mktemp -d /tmp/k-spider-rehearsal.XXXXXXXX)
admin='' crawler='' process=''
# 只停止本次派生的子进程。异常路径也必须等待数据库退出后才能删除工作区。
cleanup() {
  result=$?
  trap - EXIT INT TERM
  for pid in "$crawler" "$process" "$admin"; do
    [[ -n "$pid" ]] || continue
    kill -TERM "$pid" 2>/dev/null || true
    wait "$pid" 2>/dev/null || true
  done
  if [[ -e "$work/pg/postmaster.pid" ]]; then
    pg_ctl -D "$work/pg" -m fast -w stop || { echo "请检查临时实例 $work" >&2; exit 1; }
  fi
  rm -rf -- "$work"
  exit "$result"
}
trap cleanup EXIT
trap 'exit 130' INT
trap 'exit 143' TERM
mkdir "$work/releases"
cp -R "$1" "$work/releases/candidate"
scripts/switch-release.sh "$work" candidate
pkg="$work/current"
unset PGHOSTADDR PGSERVICE PGSERVICEFILE PGPASSWORD PGOPTIONS PGSSLMODE
export PGHOST="$work" PGPORT=5432 PGUSER=release_test PGDATABASE=postgres
initdb -D "$work/pg" --locale=C -E UTF8 -U "$PGUSER" -A trust >/dev/null
pg_ctl -D "$work/pg" -l "$work/postgres.log" -o "-h '' -k $work -p $PGPORT" -w start
sql() { psql -XqAt -v ON_ERROR_STOP=1 "$@"; }
sql -1 -f "$pkg/db/001_business_tables.sql" -f "$pkg/db/002_sys_tables.sql" -f "$pkg/db/003_auth_tables.sql"
# 首行沿用仓储测试的字节断言。渠道无调度计划，采集进程只验证注册和重连。
sql -1 -f - <<'SQL'
INSERT INTO channel_category(name,path) VALUES ('联调','test-site');
INSERT INTO channel(category_id,channel_name,source_adapter,detail_adapter)
VALUES (1,'测试渠道','test.list','test.detail');
INSERT INTO data_source(channel_id,record_key,adapter,raw,detail_adapter,exec_status)
VALUES (1,'test-site:sha256:web-fixture-1','test.list','hello from k-spider real postgres','test.detail','success');
INSERT INTO data_detail(channel_id,source_id,record_key,fetch_url,adapter,raw)
VALUES (1,1,'test-detail','https://example.invalid/1','test.detail','hello detail from real postgres');
SQL
export K_SPIDER_LIVE_DB="Host=$work;Port=$PGPORT;Username=$PGUSER;Database=$PGDATABASE"
dotnet test k-spider-dotnet.sln -c Release --filter 'TestCategory=Live' -v minimal
sql -f web/tests/live/fixtures/cancel-task.sql
# 使用仓库登记的完整响应，在新库中验证实际加工与恢复后的幂等性。
sql -1 -v fixtures="$PWD/src/k-spider-test/TestData/" -f - <<'SQL'
INSERT INTO data_source(channel_id,record_key,adapter,raw,detail_adapter,exec_status)
VALUES (1,'stats','stats.zxfb.list',pg_read_binary_file(:'fixtures'||'stats_policy_list.html'),'stats.zxfb.detail','success'),
       (1,'csrc','csrc.news.list',pg_read_binary_file(:'fixtures'||'csrc_policy_list.html'),'web.html.detail','success'),
       (1,'ths','ths.today.list',pg_read_binary_file(:'fixtures'||'ths_article_list_today.html'),'web.html.detail','success');
INSERT INTO data_detail(channel_id,source_id,record_key,fetch_url,adapter,raw)
SELECT 1,s.id,s.record_key,v.url,s.detail_adapter,pg_read_binary_file(:'fixtures'||v.file)
FROM data_source s JOIN (VALUES
    ('stats','https://www.stats.gov.cn/sj/zxfb/202609/t20260930_1965449.html','stats_policy_detail.html'),
    ('csrc','https://www.csrc.gov.cn/csrc/c106311/c7657131/content.shtml','csrc_policy_detail.html'),
    ('ths','https://news.10jqka.com.cn/20260930/c680400243.shtml','ths_article_detail.html')
) AS v(key,url,file) ON s.record_key=v.key;
SQL
# 同时申请两枚端口，避免两次随机分配得到同一值。
read -r rest grpc < <(node -e '
  const net = require("node:net"), a = net.createServer(), b = net.createServer()
  a.listen(0,"127.0.0.1",()=>b.listen(0,"127.0.0.1",()=>{
    console.log(a.address().port,b.address().port)
    a.close()
    b.close()
  }))')
export LIVE_BASE_URL="http://127.0.0.1:$rest"
run_role() {
  local role="$1"
  shift
  cd "$pkg/$role"
  exec env -i PATH="$PATH" HOME="$work" DOTNET_ENVIRONMENT=Production \
    K_SPIDER__Database__ConnectionString="$K_SPIDER_LIVE_DB" \
    K_SPIDER__Admin__Endpoints__RestPort="$rest" K_SPIDER__Admin__Endpoints__GrpcPort="$grpc" \
    K_SPIDER__Crawler__AdminAddress="http://127.0.0.1:$grpc" \
    "./k-spider-$role" "$@" >>"$work/$role.log" 2>&1
}
# 用发布包的真实接口确认本次启动完成，旧的数据库在线镜像不代表新流已连接。
ready() {
  for ((i=0; i<60; i++)); do
    kill -0 "$admin" "$crawler" "$process" || return 1
    if node -e '
      const get = async path => {
        const res = await fetch(process.env.LIVE_BASE_URL+path,{signal:AbortSignal.timeout(2000)})
        if (!res.ok) throw Error()
        return path==="/api/health" ? res.text() : res.json()
      }
      Promise.all([get("/api/health"),get("/api/operations"),get("/api/articles")])
        .then(([,ops,articles])=>{
          const current=articles.items.filter(a=>a.inputState==="current" && a.status==="success")
          if(ops.onlineNodes!==1 || !ops.lastCycleAt || current.length!==3 ||
             !current.some(a=>a.title.includes("吴清主席")) || !current.some(a=>a.title.includes("四箭齐发")))
            process.exitCode=1
        }).catch(()=>process.exitCode=1)'; then
      return 0
    fi
    sleep 0.5
  done
  echo '等待节点、周期心跳和文章超时' >&2
  return 1
}
run_role admin & admin=$!
run_role crawler & crawler=$!
run_role process --watch 2 --limit 10 & process=$!
ready
# 用同一批输入逐一核对重放与增量，显式排除仓储测试中的未支持条目。
sql -c "INSERT INTO sys_article_job(kind,status,from_id,to_id)
        SELECT 'replay','queued',min(id),max(id) FROM data_detail WHERE record_key IN ('stats','csrc','ths')"
for attempt in {1..30}; do
  replay=$(sql -c "SELECT status,succeeded,failed,skipped FROM sys_article_job WHERE kind='replay'")
  [[ "$replay" == 'completed|3|0|0' ]] && break
  sleep 0.5
done
[[ "$replay" == 'completed|3|0|0' ]] || { echo '三条文章重放未按预期完成' >&2; exit 1; }
ready
echo '统计局、证监会、同花顺文章增量与重放结果核对通过'
pnpm --dir web test:e2e:live
kill -TERM "$admin"
wait "$admin"
admin=''
run_role admin & admin=$!
ready
echo '管理端重启后节点重新注册，文章与周期心跳可读'
kill -TERM "$crawler" "$process" "$admin"
wait "$crawler"; crawler=''
wait "$process"; process=''
wait "$admin"; admin=''

# 停写后只向第二个全新库恢复。汇总相等还需核对原文与加工结果是否逐字节保留。
snapshot() {
  sql -d "$1" -f "$pkg/verify-restore.sql"
  sql -d "$1" -c "SELECT id,encode(raw,'base64') FROM data_detail ORDER BY id;
                  SELECT detail_id,title,body FROM processed_article ORDER BY detail_id;"
}
snapshot postgres > "$work/before"
pg_dump -Fc -Z0 -f "$work/backup.dump" postgres
createdb -T template0 restored
pg_restore --exit-on-error --single-transaction -d restored "$work/backup.dump"
snapshot restored > "$work/after"
cmp "$work/before" "$work/after"
export K_SPIDER_LIVE_DB="Host=$work;Port=$PGPORT;Username=$PGUSER;Database=restored"
(run_role process --limit 100)
snapshot restored > "$work/repeated"
cmp "$work/after" "$work/repeated"
echo '备份还原、原文与文章比对、恢复后增量复跑通过'
