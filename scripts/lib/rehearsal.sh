#!/usr/bin/env bash
# 两个入口共用同一套包校验、库隔离、故障注入和恢复断言。调用者提供平台相关的测试函数。
stage() {
  phase="$1"
  printf '[%s] %s\n' "$(date -u +%FT%TZ)" "$phase"
}
stage 发布完整性检查
work=$(mktemp -d /tmp/k-spider-rehearsal.XXXXXXXX)
admin='' crawler='' process=''
# 只停止本次派生的子进程。异常路径也必须等待数据库退出后才能删除工作区。
cleanup() {
  result=$?
  trap - EXIT INT TERM ERR
  if [[ "$result" != 0 ]]; then
    # 只输出固定字段和已知异常类型，不复制原始服务日志、连接串、正文或备份。
    printf '演练失败 阶段=%s 退出码=%s 行号=%s\n' "$phase" "$result" "${failure_line:-未知}" >&2
    for role in admin crawler process; do
      if [[ -s "$work/$role.log" ]]; then
        types=$(LC_ALL=C grep -Eo '[A-Za-z]+Exception' "$work/$role.log" | sort -u | head -10 | paste -sd, - || true)
        printf '%s 异常类型 %s\n' "$role" "${types:-无}" >&2
      fi
    done
  fi
  for pid in "$crawler" "$process" "$admin"; do
    [[ -n "$pid" ]] || continue
    kill -TERM "$pid" 2>/dev/null || true
    wait "$pid" 2>/dev/null || true
  done
  if [[ -e "$work/standby/postmaster.pid" ]]; then
    pg_ctl -D "$work/standby" -m fast -w stop || { echo "请检查隔离还原实例 $work" >&2; exit 1; }
  fi
  if [[ -e "$work/pg/postmaster.pid" ]]; then
    pg_ctl -D "$work/pg" -m fast -w stop || { echo "请检查临时实例 $work" >&2; exit 1; }
  fi
  rm -rf -- "$work"
  exit "$result"
}
trap 'failure_line=$LINENO' ERR
trap cleanup EXIT
trap 'exit 130' INT
trap 'exit 143' TERM
mkdir "$work/releases"
cp -R "$1" "$work/releases/candidate"
if [[ -n "$previous_package" ]]; then
  cp -R "$previous_package" "$work/releases/previous"
  scripts/switch-release.sh "$work" previous
fi
scripts/switch-release.sh "$work" candidate
pkg="$work/current"
# 验证来源格式再输出白名单字段。清单包含源码标记和三份 DDL，但不代替来源信任。
[[ $(cat "$pkg/SOURCE") =~ ^[a-f0-9]{40}[[:space:]](clean|modified)$ && -x "$pkg/probe-admin.sh" ]] ||
  { echo '候选版缺少来源记录或探活工具' >&2; exit 1; }
digest=(sha256sum)
if ! command -v sha256sum >/dev/null 2>&1; then digest=(shasum -a 256); fi
echo "发布来源 $(cat "$pkg/SOURCE")"
echo "发布清单 $( "${digest[@]}" "$pkg/SHA256SUMS" | cut -d' ' -f1)"
grep -E '^[a-f0-9]{64}  \./db/00[123]_[a-z_]+\.sql$' "$pkg/SHA256SUMS"
unset PGHOSTADDR PGSERVICE PGSERVICEFILE PGPASSWORD PGOPTIONS PGSSLMODE
export PGHOST="$work" PGPORT=5432 PGUSER=release_test PGDATABASE=postgres
stage 临时数据库与基线
initdb -D "$work/pg" --locale=C -E UTF8 -U "$PGUSER" -A trust >/dev/null
pg_ctl -D "$work/pg" -l "$work/postgres.log" -o "-h '' -k $work -p $PGPORT" -w start
sql() { psql -XqAt -v ON_ERROR_STOP=1 "$@"; }
# 提供旧包时先用旧基线建库写入样本，再由 Linux 验证函数执行候选基线。
baseline=${previous_package:-$pkg}
sql -1 -f "$baseline/db/001_business_tables.sql" -f "$baseline/db/002_sys_tables.sql" -f "$baseline/db/003_auth_tables.sql"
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
stage 数据库验证
storage_tests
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
reserve_ports
export LIVE_BASE_URL="http://127.0.0.1:$rest"
run_role() {
  local role="$1"
  shift
  cd "$pkg/$role"
  exec env -i PATH="$PATH" HOME="$work" DOTNET_ENVIRONMENT=Production \
    K_SPIDER__Database__ConnectionString="$K_SPIDER_LIVE_DB" \
    K_SPIDER__Admin__Monitoring__IntervalSeconds=2 \
    K_SPIDER__Admin__Endpoints__RestPort="$rest" K_SPIDER__Admin__Endpoints__GrpcPort="$grpc" \
    K_SPIDER__Crawler__AdminAddress="http://127.0.0.1:$grpc" \
    "./k-spider-$role" "$@" >>"$work/$role.log" 2>&1
}
# 用发布包的真实接口确认本次启动完成，旧的数据库在线镜像不代表新流已连接。
ready() {
  for ((i=0; i<60; i++)); do
    for pid in "$admin" "$crawler" "$process"; do
      kill -0 "$pid" || return 1
    done
    if probe_ready >"$work/probe" 2>&1; then
      return 0
    fi
    sleep 0.5
  done
  grep -E '^未就绪 [a-zA-Z0-9_/-]+$' "$work/probe" >&2 || true
  echo '等待节点、周期心跳和文章超时' >&2
  return 1
}
start_services() {
  run_role admin & admin=$!
  run_role crawler & crawler=$!
  run_role process --watch 2 --limit 10 & process=$!
  ready
}
stop_services() {
  kill -TERM "$crawler" "$process" "$admin"
  wait "$crawler"; crawler=''
  wait "$process"; process=''
  wait "$admin"; admin=''
}
stage 服务启动与增量重放
start_services
# 用同一批输入逐一核对重放与增量，显式排除仓储测试中的未支持条目。
sql -c "INSERT INTO sys_article_job(kind,status,from_id,to_id,request_id)
        SELECT 'replay','queued',min(id),max(id),gen_random_uuid() FROM data_detail WHERE record_key IN ('stats','csrc','ths')"
for attempt in {1..30}; do
  replay=$(sql -c "SELECT status,succeeded,failed,skipped FROM sys_article_job WHERE kind='replay'")
  [[ "$replay" == 'completed|3|0|0' ]] && break
  sleep 0.5
done
[[ "$replay" == 'completed|3|0|0' ]] || { echo '三条文章重放未按预期完成' >&2; exit 1; }
ready
echo '统计局、证监会、同花顺文章增量与重放结果核对通过'
# 以后台成功采样为准，避免空表也通过备份还原比对。
for attempt in {1..20}; do
  [[ $(sql -c "SELECT count(*) FROM sys_monitor_sample") != 0 ]] && break
  sleep 0.5
done
[[ $(sql -c "SELECT count(*) FROM sys_monitor_sample") != 0 ]] || { echo '等待巡检样本超时' >&2; exit 1; }
stage 控制台读写
console_tests
stage 管理端重启重连
"$pkg/probe-admin.sh" "$rest"
kill -TERM "$admin"
wait "$admin"
admin=''
# 探针必须在管理端退出后仍能报告故障，且重启后的同一端口恢复正常。
if "$pkg/probe-admin.sh" "$rest" >"$work/alert" 2>&1; then exit 1; else [[ $? == 1 ]]; fi
grep -qx '管理端或数据库探活失败' "$work/alert"
run_role admin & admin=$!
ready
"$pkg/probe-admin.sh" "$rest"
echo '独立探测收到停机告警并确认恢复'
echo '管理端重启后节点重新注册，文章与周期心跳可读'
# 持久化的请求编号须跨进程有效。模拟原回执丢失，再次提交已完成区间，不得复位游标或更新时间。
IFS='|' read -r original_id original_time request < <(sql -c "SELECT id,update_time,json_build_object(
    'fromId',from_id,'toId',to_id,'requestId',request_id) FROM sys_article_job WHERE kind='replay'")
reply=$(curl -q --noproxy '*' --max-time 5 -fsS -w ':%{http_code}' -H 'Content-Type: application/json' \
  -d "$request" "$LIVE_BASE_URL/api/article-jobs")
[[ $reply == "{\"id\":$original_id}:202" ]]
[[ $(sql -c "SELECT id,update_time,status FROM sys_article_job WHERE kind='replay'") == "$original_id|$original_time|completed" ]]
echo '跨重启重放回执核对通过'
stop_services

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
stage 备份还原与内容核对
snapshot postgres > "$work/before"
pg_dump -Fc -Z0 -f "$work/backup.dump" postgres
createdb -T template0 restored
pg_restore --exit-on-error --single-transaction -d restored "$work/backup.dump"
# 在还原库的独立副本内验证等长改写，保留原始还原结果。
sql -d restored -f "$pkg/verify-restore.sql" > "$work/clean"
for target in request_id sys_monitor_sample data_source processed_article sys_detail_fault sys_host_cooldown review_id retry_first last_progress_at resumed_at \
  next_lane fresh_pending upgrade_pending retry_pending oldest_ready_at upgrade_since last_success_at; do
  if [[ $target == request_id ]]; then
    mutation="UPDATE sys_article_job SET request_id=gen_random_uuid() WHERE kind='replay'"
  elif [[ $target == sys_monitor_sample ]]; then
    # 至少完成过一次真实后台巡检，否则空表改写无法被恢复核对发现。
    mutation="UPDATE sys_monitor_sample SET alerts=alerts+1"
  elif [[ $target == data_source ]]; then
    mutation="UPDATE data_source SET raw=set_byte(raw,0,get_byte(raw,0)#1) WHERE id=1"
  elif [[ $target == sys_detail_fault ]]; then
    mutation="UPDATE sys_detail_fault SET input_hash=sha256('changed'::bytea)"
  elif [[ $target == sys_host_cooldown ]]; then
    mutation="UPDATE sys_host_cooldown SET cooldown_until=cooldown_until+interval '1 minute'"
  elif [[ $target == review_id ]]; then
    mutation="UPDATE sys_host_cooldown SET review_id=gen_random_uuid()"
  elif [[ $target == next_lane ]]; then
    mutation="UPDATE sys_article_job SET next_lane=(coalesce(next_lane,0)+1)%3 WHERE kind='incremental'"
  elif [[ $target == fresh_pending || $target == upgrade_pending || $target == retry_pending ]]; then
    mutation="UPDATE sys_article_job SET $target=coalesce($target,0)+1 WHERE kind='incremental'"
  elif [[ $target == oldest_ready_at || $target == upgrade_since || $target == last_success_at ]]; then
    mutation="UPDATE sys_article_job SET $target=coalesce($target,now())+interval '1 minute' WHERE kind='incremental'"
  elif [[ $target == resumed_at ]]; then
    mutation="UPDATE sys_article_job SET resumed_at=now() WHERE kind='replay'"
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
echo '后台巡检已采样，还原副本的告警计数改写被检出'
echo '详情隔离与主机冷却改写均被检出'
echo '主机恢复编号与加工轮转标记改写均被检出'
echo '三类待办、轮转位置与三个进度时间改写均被检出'
snapshot restored > "$work/after"
cmp "$work/before" "$work/after"
export K_SPIDER_LIVE_DB="Host=$work;Port=$PGPORT;Username=$PGUSER;Database=restored"
(run_role process --limit 100)
snapshot restored > "$work/repeated"
cmp "$work/after" "$work/repeated"
echo '备份还原、原文与文章比对、恢复后增量复跑通过'

# 在副本上用登记的原文检查身份序列、新增关联和增量消费，保留还原库供后续验收。
stage 恢复后增量写入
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

# 数据摘要相同并不保证结构完整。只在隔离副本模拟丢失唯一键，要求管理端因对应表的启动检查退出。
stage 缺失唯一键拒绝启动
createdb -T restored probe_schema
sql -d probe_schema -c 'DROP INDEX sys_host_review_idx'
sql -d probe_schema -f "$pkg/verify-restore.sql" > "$work/incomplete"
cmp "$work/clean" "$work/incomplete"
restored_connection=$K_SPIDER_LIVE_DB
export K_SPIDER_LIVE_DB="Host=$work;Port=$PGPORT;Username=$PGUSER;Database=probe_schema"
# 分开保存预期失败的日志，不能拿上一次启动记录充当证据。
mv "$work/admin.log" "$work/admin-before-restore.log"
(ulimit -c 0; run_role admin) & admin=$!
for attempt in {1..60}; do
  kill -0 "$admin" 2>/dev/null || break
  sleep 0.25
done
if kill -0 "$admin" 2>/dev/null || wait "$admin" 2>"$work/rejected-exit.log"; then
  echo '缺主机恢复唯一键时管理端未按预期拒绝启动' >&2
  exit 1
fi
admin=''
grep -q '数据库必要表、列类型或唯一约束不匹配.*sys_host_cooldown' "$work/admin.log"
echo '还原副本缺少主机恢复唯一键时启动检查拒绝服务'

# 独立副本保留原还原现场。禁止带真实调度或在途任务启动，且必须观察到本次新心跳及新重放。
stage 恢复副本三服务复验
createdb -T restored probe_services
export K_SPIDER_LIVE_DB="Host=$work;Port=$PGPORT;Username=$PGUSER;Database=probe_services"
# 业务基线的默认计划是非空 JSON 对象 {}。仅允许原始空计划，不把异常值或禁用的真实计划当成夹具。
safe_copy="SELECT NOT EXISTS(SELECT FROM channel WHERE schedule IS DISTINCT FROM '{}'::jsonb)
  AND NOT EXISTS(SELECT FROM sys_task WHERE status IN ('pushing','pushed','running','push_failed','run_failed'))"
# 在同一副本中用可回滚的反例校验两个独立条件，不修改待恢复数据。
[[ $(sql -d probe_services -c "BEGIN; UPDATE channel SET schedule=jsonb_build_object('enabled',true,'interval_seconds',60) WHERE id=1; $safe_copy; ROLLBACK") == f ]] || { echo "副本阻断检查失效" >&2; exit 1; }
[[ $(sql -d probe_services -c "BEGIN; INSERT INTO sys_task(node_id,task_type,task_detail,status)
  VALUES (gen_random_uuid(),'channel_round','{}','pushed'); $safe_copy; ROLLBACK") == f ]] || { echo "副本阻断检查失效" >&2; exit 1; }
[[ $(sql -d probe_services -c "$safe_copy") == t ]] || { echo '副本存在非空计划或未完结任务，拒绝启动' >&2; exit 1; }
echo '空计划可启动，真实计划和在途任务阻断检查通过'
# 用旧版结果核对恢复后的增量消费，避免仅观察到备份带来的文章和历史心跳。
previous=$(sql -d probe_services -c "SELECT max(id) FROM sys_article_job")
sql -d probe_services -c "UPDATE processed_article SET parser_version=1 WHERE status='success'"
start_services
[[ $(sql -d probe_services -c "SELECT count(*) FROM sys_article_job WHERE kind='incremental'
  AND id>$previous AND succeeded=3 AND failed=0") == 1 ]] || { echo "换版重算条数不符" >&2; exit 1; }
job=$(sql -d probe_services -c "INSERT INTO sys_article_job(kind,status,from_id,to_id)
  SELECT 'replay','queued',min(id),max(id) FROM data_detail WHERE record_key IN ('stats','csrc','ths') RETURNING id")
for attempt in {1..30}; do
  checked=$(sql -d probe_services -c "SELECT EXISTS(SELECT FROM sys_article_job WHERE id>$previous AND kind='incremental')
    AND EXISTS(SELECT FROM sys_article_job WHERE id=$job AND status='completed' AND succeeded=3
      AND failed=0 AND skipped=0 AND last_progress_at IS NOT NULL)")
  [[ $checked == t ]] && break
  sleep 0.5
done
[[ $checked == t ]] || { echo '恢复副本未产生新加工心跳或未完成重放' >&2; exit 1; }
ready
stop_services
export K_SPIDER_LIVE_DB=$restored_connection
echo '恢复副本三服务启动、节点注册、新心跳与重放通过'

# 新集群不继承原实例的目录和数据库。额外构造非空计划、在途任务，恢复后只读核对并保持隔离。
stage 独立实例冷恢复与在途任务阻断
createdb -T restored cold_input
sql -d cold_input -1 -c "
  UPDATE channel SET schedule=jsonb_build_object('enabled',true,'interval_seconds',60) WHERE id=1;
  INSERT INTO sys_task(node_id,task_type,task_detail,status)
  VALUES (gen_random_uuid(),'channel_round',jsonb_build_object('channel_id',1),'running');"
snapshot cold_input >"$work/cold-before"
pg_dump -Fc -Z0 -f "$work/cold.dump" cold_input
mkdir "$work/socket"
# 从原实例取毫秒时间，秒级计时会把小样本恢复误记为零。
start_ms=$(sql -c "SELECT floor(extract(epoch FROM clock_timestamp())*1000)::bigint")
initdb -D "$work/standby" --locale=C -E UTF8 -U "$PGUSER" -A trust >/dev/null
pg_ctl -D "$work/standby" -l "$work/standby.log" -o "-h '' -k $work/socket -p $PGPORT" -w start
(
  export PGHOST="$work/socket"
  [[ $(sql -c 'SHOW data_directory') -ef "$work/standby" ]]
  pg_restore --exit-on-error --single-transaction -d postgres "$work/cold.dump"
  snapshot postgres >"$work/cold-after"
  cmp "$work/cold-before" "$work/cold-after"
  [[ $(sql -c "$safe_copy") == f ]]
  [[ $(sql -c "SELECT count(*) FROM sys_task WHERE status='running'") == 1 ]]
)
end_ms=$(sql -c "SELECT floor(extract(epoch FROM clock_timestamp())*1000)::bigint")
[[ $end_ms -gt $start_ms ]] || { echo '恢复计时无效' >&2; exit 1; }
echo "独立实例恢复核对通过 耗时毫秒=$((end_ms-start_ms)) 在途任务已阻断"
pg_ctl -D "$work/standby" -m fast -w stop


if [[ -n "$previous_package" ]]; then
  stage 新旧版本切换与回退
  # 仅在隔离副本测试。旧应用读取已升级系统表，再切回候选包核对内容与增量。
  createdb -T restored probe_versions
  [[ $(sql -d probe_versions -c "$safe_copy") == t ]] || { echo "跨版副本不满足启动条件" >&2; exit 1; }
  export K_SPIDER_LIVE_DB="Host=$work;Port=$PGPORT;Username=$PGUSER;Database=probe_versions"
  for version in previous candidate; do
    scripts/switch-release.sh "$work" --rollback
    [[ $(readlink "$work/current") == "releases/$version" ]] || { echo "切换目标不符" >&2; exit 1; }
    before=$(sql -d probe_versions -c "SELECT max(id) FROM sys_article_job")
    start_services
    for attempt in {1..30}; do
      count=$(sql -d probe_versions -c "SELECT count(*) FROM sys_article_job WHERE kind='incremental' AND id>$before")
      [[ $count -gt 0 ]] && break
      sleep 0.5
    done
    [[ $count -gt 0 ]] || { echo "切换后未产生新心跳" >&2; exit 1; }
    stop_services
  done
  export K_SPIDER_LIVE_DB=$restored_connection
  echo '回退与再升级后均有新心跳，三服务可用'
fi
