#!/usr/bin/env bash
# 全程使用本次初始化的私有实例。只接收数字负载参数与已登记样文代号。
set -euo pipefail
cd "$(dirname "$0")/.."
unset K_SPIDER_STORAGE_SOCKET K_SPIDER_SEARCH_SOCKET
storage=0
search=0
if [[ ${1-} == --search || ${1-} == --pressure || ${1-} == --queue || ${1-} == --clients ]]; then
  if [[ $# != 2 || ! $2 =~ ^(600|30000|300000)$ ]]; then
    echo '用法：bash scripts/measure-capacity.sh --search|--pressure|--queue|--clients 600|30000|300000' >&2
    exit 2
  fi
  # 检索档共用私有实例防护和六篇母本，均不创建试验索引。
  search=$1
  set -- "$2" 5 100 4 0 corpus base
elif [[ ${1-} == --storage ]]; then
  if [[ $# != 3 || ! $2 =~ ^(csrc|ths|stats|nbd|sina|sina-rich)$ || ! $3 =~ ^[1-9][0-9]{2,3}$ ]]; then
    echo '用法：bash scripts/measure-capacity.sh --storage 样文代号 存量篇数（100–9999）' >&2
    exit 2
  fi
  # 固定同样的二十条新增和一次重放，避免各档以不同的写入量比较恢复。
  storage=1
  set -- "$3" 5 100 4 0 "$2" base
fi
if [[ $# -lt 5 || $# -gt 9 || ( $storage == 0 && ! ${6-csrc} =~ ^(csrc|ths|stats|mixed|mixed-concurrent|corpus)$ ) || ! ${7-base} =~ ^(base|gin|zh-base|zh-gin)$ ]]; then
  echo '用法：bash scripts/measure-capacity.sh 初始文章数 每秒详情数 加工批量 观察秒数 停机秒数 [csrc|ths|stats|mixed|mixed-concurrent|corpus] [base|gin|zh-base|zh-gin] [轮询秒数] [重放间隔秒数]' >&2
  exit 2
fi
for value in "${@:1:5}" "${8-1}" "${9-4}"; do
  [[ "$value" =~ ^[0-9]{1,6}$ ]] || { echo '只允许非负整数' >&2; exit 2; }
done
# 低速档按条计时，仍须满足每五条中一条历史回填。整组投递档保留原有速率约束。
rate=$((10#$2))
duration=$((10#$4 + (10#$5 > 0 ? 6 + 10#$5 : 0)))
watch=${8-1}
replay=${9-4}
if ((rate < 1 || rate > 200 || (rate >= 5 && rate % 5 != 0) || duration * rate % 5 != 0 ||
    10#$watch < 1 || 10#$watch > 30 || 10#$replay < 1 || 10#$replay > 180 || duration > 100 * 10#$replay)); then
  echo '速率、整组数量、轮询或重放间隔不符合演练范围' >&2
  exit 2
fi
umask 077
unset K_SPIDER_LIVE_PACKAGE K_SPIDER_CAPACITY_GIN PGHOSTADDR PGSERVICE PGSERVICEFILE PGPASSWORD PGOPTIONS PGSSLMODE
for tool in initdb pg_ctl dotnet; do
  command -v "$tool" >/dev/null || { echo "缺少本机工具 $tool" >&2; exit 1; }
done
# 应用宿主不会从 PATH 反查用户目录中的 SDK。只在当前命令确实来自该安装时补齐。
if [[ -z "${DOTNET_ROOT:-}" && "$(command -v dotnet)" -ef "$HOME/.dotnet/dotnet" ]]; then
  export DOTNET_ROOT="$HOME/.dotnet"
fi
work=$(mktemp -d /tmp/k-spider-capacity.XXXXXXXX)
cleanup() {
  trap - EXIT INT TERM
  if [[ -e "$work/pg/postmaster.pid" ]]; then
    pg_ctl -D "$work/pg" -m fast -w stop || { echo "临时实例未停机 $work" >&2; exit 1; }
  fi
  rm -rf -- "$work"
}
trap cleanup EXIT
trap 'exit 130' INT
trap 'exit 143' TERM
# 字符分类影响可提取的三元组。中文组只改 LC_CTYPE，保留相同的排序规则。
ctype=C
if [[ ${7-base} == zh-* ]]; then ctype=zh_CN.UTF-8; fi
initdb -D "$work/pg" --locale=C --lc-ctype="$ctype" -E UTF8 -U load_test -A trust >/dev/null
trial=""
if [[ $search != 0 ]]; then
  export K_SPIDER_SEARCH_SOCKET="$work"
  trial=" -c k_spider.search_socket=$work"
fi
if [[ $storage == 1 ]]; then
  for tool in pg_dump pg_restore createdb; do command -v "$tool" >/dev/null || exit 1; done
  export K_SPIDER_STORAGE_SOCKET="$work"
  trial=" -c k_spider.storage_socket=$work"
fi
if [[ ${7-base} == *gin ]]; then
  # 试验要求客户端和本次新建服务器的套接字标记一致，普通 Live 和环境残留均不能开启。
  export K_SPIDER_CAPACITY_GIN="$work"
  trial=" -c k_spider.trial_socket=$work"
fi
# 只在私有集群记录事务提交时间，服务配置和外部数据库不需要开启此选项。
pg_ctl -D "$work/pg" -l "$work/server.log" -o "-h '' -k $work -p 5432 -c track_commit_timestamp=on$trial" -w start
export K_SPIDER_LIVE_DB="Host=$work;Port=5432;Username=load_test;Database=postgres"
export K_SPIDER_CAPACITY="$1,$2,$3,$4,$5,$watch,$replay"
export K_SPIDER_CAPACITY_SAMPLE="${6-csrc}"
# VSTest 未命中筛选也可能返回零，须同时检查只在完成对账后输出的标记。
if [[ $search != 0 ]]; then
  test_name=ArticleSearchWindowsAndCancellation
  marker=检索窗口对账完成
  if [[ $search == --pressure ]]; then
    test_name=ArticleSearchUnderWritePressure
    marker=并发读写对账完成
  elif [[ $search == --queue ]]; then
    test_name=ArticleSearchAdmissionAndDeadlines
    marker=检索排队对账完成
  elif [[ $search == --clients ]]; then
    test_name=ArticleSearchAcrossClients
    marker=多端检索对账完成
  fi
  dotnet test tests/k-spider-crawler-tests -c Release --filter "FullyQualifiedName~$test_name" \
    --logger 'console;verbosity=detailed' | tee "$work/result"
  grep -q "$marker 存量=$1 " "$work/result"
  exit 0
fi
dotnet test tests/k-spider-crawler-tests -c Release --filter 'FullyQualifiedName~MixedLoadRecoversAndBalances' \
  --logger 'console;verbosity=detailed' | tee "$work/result"
grep -q '混合负载对账完成' "$work/result"
if [[ $storage == 1 ]]; then grep -q '存储恢复对账完成' "$work/result"
elif [[ -n "$trial" ]]; then grep -q '隔离检索索引就绪' "$work/result"; fi
