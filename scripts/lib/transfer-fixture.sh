#!/usr/bin/env bash
# 仅供 SSH 演练调用。产生跨机恢复样本时只连接自己刚创建的套接字，不接受外部备份或连接串。
set -euo pipefail
umask 077
[[ $# == 1 && "$1" == /tmp/k-spider-upload.* && -f "$1/candidate/READY" ]] || exit 2
work=$(mktemp -d /tmp/k-spider-fixture.XXXXXXXX)
cleanup() {
  if [[ -f "$work/pg/postmaster.pid" ]]; then
    pg_ctl -D "$work/pg" -m fast -w stop || { echo "请检查临时实例 $work" >&2; exit 1; }
  fi
  rm -rf -- "$work"
}
trap cleanup EXIT
trap 'exit 130' INT
trap 'exit 143' TERM
unset PGHOSTADDR PGSERVICE PGSERVICEFILE PGPASSWORD PGOPTIONS PGSSLMODE
export PGHOST="$work" PGPORT=5432 PGUSER=release_test PGDATABASE=postgres
initdb -D "$work/pg" --locale=C -E UTF8 -U "$PGUSER" -A trust >/dev/null
pg_ctl -D "$work/pg" -l "$work/postgres.log" -o "-h '' -k $work -p $PGPORT" -w start
[[ $(psql -XqAt -c 'SHOW data_directory') -ef "$work/pg" ]]
pkg="$1/candidate"
psql -Xq -v ON_ERROR_STOP=1 -1 -f "$pkg/db/001_business_tables.sql" -f "$pkg/db/002_sys_tables.sql" \
  -f "$pkg/db/003_auth_tables.sql" -v fixtures="$PWD/src/k-spider-test/TestData/" -f - <<'SQL'
INSERT INTO channel_category(name,path) VALUES ('异机恢复','restore');
INSERT INTO channel(category_id,channel_name,source_adapter,detail_adapter,status)
VALUES (1,'登记样本','stats.zxfb.list','stats.zxfb.detail','paused');
INSERT INTO data_source(channel_id,record_key,adapter,raw,detail_adapter,exec_status)
VALUES (1,'stats','stats.zxfb.list',pg_read_binary_file(:'fixtures'||'stats_policy_list.html'),'stats.zxfb.detail','success');
INSERT INTO data_detail(channel_id,source_id,record_key,fetch_url,adapter,raw)
VALUES (1,1,'stats','https://www.stats.gov.cn/sj/zxfb/202609/t20260930_1965449.html',
        'stats.zxfb.detail',pg_read_binary_file(:'fixtures'||'stats_policy_detail.html'));
SQL
psql -XqAt -v ON_ERROR_STOP=1 -f "$pkg/verify-restore.sql" >"$1/fixture.snapshot"
pg_dump -Fc -Z0 -f "$1/fixture.dump" postgres
