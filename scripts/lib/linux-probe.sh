#!/usr/bin/env bash
# 测试机只需 PostgreSQL 工具与系统 Python，不安装 SDK、浏览器或常驻服务。
set -euo pipefail
umask 077
cd "$(dirname "$0")/../.."
[[ $(uname -s) == Linux && $# == 1 && "$1" == "$PWD/candidate" && -f "$1/READY" ]]
uname -sm
export PATH="$(pg_config --bindir):$PATH"
postgres --version
previous_package=''
if [[ -d "$PWD/previous" ]]; then previous_package="$PWD/previous"; fi

# 对同一临时库复跑幂等基线，确认非空原文与身份序列仍有效。
storage_tests() {
  sql -1 -f "$pkg/db/001_business_tables.sql" -f "$pkg/db/002_sys_tables.sql" -f "$pkg/db/003_auth_tables.sql"
  [[ $(sql -c "SELECT count(*) FROM data_detail WHERE raw='hello detail from real postgres'::bytea") == 1 ]]
  echo 'Linux 非空数据库基线升级通过'
}
reserve_ports() {
  read -r rest grpc < <(python3 - <<'PY'
import socket
with socket.socket() as a, socket.socket() as b:
    a.bind(('127.0.0.1',0))
    b.bind(('127.0.0.1',0))
    print(a.getsockname()[1],b.getsockname()[1])
PY
)
}
probe_ready() {
  python3 - <<'PY'
import http.client,json,os,sys
from urllib.parse import urlsplit
port = urlsplit(os.environ["LIVE_BASE_URL"]).port
def get(path):
    c=http.client.HTTPConnection("127.0.0.1",port,timeout=2)
    try:
        c.request("GET","/api/"+path)
        response=c.getresponse()
        if response.status!=200:
            raise ValueError()
        return response.read() if path=="health" else json.load(response)
    except Exception:
        sys.exit("未就绪 "+path)
    finally:
        c.close()
for path in ("health","nodes","raw-data/sources","detail-faults","article-faults","article-jobs/history"):
    get(path)
ops=get("operations")
if ops["onlineNodes"]!=1 or ops["detailFaults"] or not ops["lastCycleAt"]:
    sys.exit("未就绪 node_cycle")
titles=[a["title"] for a in get("articles")["items"] if a["inputState"]=="current" and a["status"]=="success"]
if len(titles)!=3 or not all(any(t in s for s in titles) for t in ("吴清主席","四箭齐发")):
    sys.exit("未就绪 articles")
PY
}
console_tests() {
  local id
  id=$(sql -c "SELECT id FROM sys_task WHERE task_detail->>'fixture'='live-cancel' AND status='pushed'")
  [[ "$id" =~ ^[0-9]+$ ]]
  curl -fsS --max-time 5 --noproxy '*' -o /dev/null "$LIVE_BASE_URL/"
  curl -fsS --max-time 5 --noproxy '*' -X POST -o /dev/null "$LIVE_BASE_URL/api/tasks/$id/cancel"
  [[ $(sql -c "SELECT status FROM sys_task WHERE id=$id") == cancelled ]]
  echo 'Linux 真实控制台请求和任务取消通过'
}
source scripts/lib/rehearsal.sh

# 只消费本次演练随包生成的固定样本。原始库无加工结果，必须由当前 Linux 程序首次产出。
if [[ -f fixture.dump || -f fixture.snapshot ]]; then
  stage 异机还原与加工
  createdb -T template0 transferred
  pg_restore --exit-on-error --single-transaction -d transferred fixture.dump
  sql -d transferred -f "$pkg/verify-restore.sql" > "$work/transferred"
  cmp fixture.snapshot "$work/transferred"
  [[ $(sql -d transferred -c "$safe_copy") == t ]]
  [[ $(sql -d transferred -c 'SELECT count(*) FROM processed_article') == 0 ]]
  (export K_SPIDER_LIVE_DB="Host=$work;Port=$PGPORT;Username=$PGUSER;Database=transferred"
   run_role process --limit 10)
  [[ $(sql -d transferred -c "SELECT count(*) FROM data_detail d JOIN processed_article a ON a.detail_id=d.id
      WHERE a.input_update_time=d.update_time AND a.status='success' AND a.title<>'' AND a.body<>''") == 1 ]]
  echo '异机夹具恢复与新增加工通过'
fi
