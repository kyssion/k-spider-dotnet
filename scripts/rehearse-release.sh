#!/usr/bin/env bash
# 在私有 PostgreSQL 和回环端口演练本机平台包。拒绝接收现成连接串或部署目录作为写入目标。
set -euo pipefail
umask 077
[[ ( $# == 1 || ( $# == 2 && "$2" == --news ) ) && "$1" == /* && -f "$1/READY" ]] || { echo '用法：rehearse-release.sh 本机自包含包绝对路径 [--news]'  >&2; exit 2; }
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
      Promise.all([get("/api/health"),get("/api/operations"),get("/api/articles"),get("/api/nodes"),
        get("/api/raw-data/sources"),get("/api/detail-faults"),get("/api/article-faults"),get("/api/article-jobs/history")])
        .then(([,ops,articles])=>{
          const current=articles.items.filter(a=>a.inputState==="current" && a.status==="success")
          if(ops.onlineNodes!==1 || ops.detailFaults!==0 || !ops.lastCycleAt || current.length!==3 ||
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
# 停写后的隔离库中补入非空运行状态，防止只验证空表。演练不向该主机发送请求。
sql -1 -f - <<'SQL'
INSERT INTO sys_host_cooldown(host,cooldown_until,last_error)
VALUES ('example.invalid',now()+interval '1 hour','来源响应 HTTP 429');
INSERT INTO sys_detail_fault(source_id,input_hash,attempts,last_error)
VALUES (1,sha256('expired'::bytea),5,'过期输入拒写');
SQL
snapshot postgres > "$work/before"
pg_dump -Fc -Z0 -f "$work/backup.dump" postgres
createdb -T template0 restored
pg_restore --exit-on-error --single-transaction -d restored "$work/backup.dump"
# 在还原库的独立副本内验证等长改写，保留原始还原结果。
sql -d restored -f "$pkg/verify-restore.sql" > "$work/clean"
for target in data_source processed_article sys_detail_fault sys_host_cooldown review_id retry_first last_progress_at; do
  if [[ $target == data_source ]]; then
    mutation="UPDATE data_source SET raw=set_byte(raw,0,get_byte(raw,0)#1) WHERE id=1"
  elif [[ $target == sys_detail_fault ]]; then
    mutation="UPDATE sys_detail_fault SET input_hash=sha256('changed'::bytea)"
  elif [[ $target == sys_host_cooldown ]]; then
    mutation="UPDATE sys_host_cooldown SET cooldown_until=cooldown_until+interval '1 minute'"
  elif [[ $target == review_id ]]; then
    mutation="UPDATE sys_host_cooldown SET review_id=gen_random_uuid()"
  elif [[ $target == last_progress_at ]]; then
    mutation="UPDATE sys_article_job SET last_progress_at=NULL WHERE kind='replay'"
  elif [[ $target == retry_first ]]; then
    mutation="UPDATE sys_article_job SET retry_first=NOT retry_first WHERE kind='incremental'"
  else
    mutation="UPDATE processed_article SET body=repeat('x',octet_length(body)) WHERE id=(SELECT min(id) FROM processed_article)"
  fi
  # 摘要脚本独立开启只读事务，故仅在一次性的独立数据库内做破坏性回归。
  createdb -T restored "probe_$target"
  sql -d "probe_$target" -c "$mutation"
  sql -d "probe_$target" -f "$pkg/verify-restore.sql" > "$work/changed"
  if cmp -s "$work/clean" "$work/changed"; then
    echo "恢复核对遗漏等长改写 $target" >&2
    exit 1
  fi
done
echo '列表和文章的等长改写均被检出'
echo '详情隔离与主机冷却改写均被检出'
echo '主机恢复编号与加工轮转标记改写均被检出'
snapshot restored > "$work/after"
cmp "$work/before" "$work/after"
export K_SPIDER_LIVE_DB="Host=$work;Port=$PGPORT;Username=$PGUSER;Database=restored"
(run_role process --limit 100)
snapshot restored > "$work/repeated"
cmp "$work/after" "$work/repeated"
echo '备份还原、原文与文章比对、恢复后增量复跑通过'

# 在副本上用登记的原文检查身份序列、新增关联和增量消费，保留还原库供后续验收。
createdb -T restored probe_increment
sql -d probe_increment -1 -f - <<'SQL'
WITH inserted AS (
  INSERT INTO data_source(channel_id,record_key,adapter,raw,detail_adapter,exec_status)
  SELECT channel_id,'restore-test',adapter,raw,detail_adapter,exec_status FROM data_source WHERE record_key='stats'
  RETURNING id,channel_id,record_key
)
INSERT INTO data_detail(channel_id,source_id,record_key,fetch_url,adapter,raw)
SELECT s.channel_id,s.id,s.record_key,d.fetch_url,d.adapter,d.raw
FROM inserted s CROSS JOIN data_detail d WHERE d.record_key='stats';
SQL
(export K_SPIDER_LIVE_DB="Host=$work;Port=$PGPORT;Username=$PGUSER;Database=probe_increment"
 run_role process --limit 100)
[[ $(sql -d probe_increment -c "SELECT count(*) FROM data_detail d JOIN processed_article a ON a.detail_id=d.id
  WHERE d.record_key='restore-test' AND a.status='success' AND a.input_update_time=d.update_time") == 1 ]]
echo '恢复后新增原文并加工当前版本通过'

# 只有显式授权的人工演练才连接外站。仍用本次创建的库，不读取部署环境的连接串或域名覆盖。
if [[ ${2:-} == --news ]]; then
  run_role admin & admin=$!
  run_role crawler --Crawler:AllowedHosts:0=feed.mix.sina.com.cn --Crawler:AllowedHosts:1=finance.sina.com.cn \
    --Crawler:AllowedHosts:2=www.nbd.com.cn --Crawler:AllowedHosts:3=www.csrc.gov.cn \
    --Crawler:AllowedHosts:4=news.10jqka.com.cn & crawler=$!
  run_role process --watch 2 --limit 10 & process=$!
  ready
  node scripts/check-news.mjs
fi
