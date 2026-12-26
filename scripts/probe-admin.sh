#!/usr/bin/env bash
# 独立探测只接受本机端口。由外部巡检器按退出码通知，绝不转发响应体或环境配置。
set -euo pipefail
[[ $# -ge 1 && $# -le 2 && "$1" =~ ^[1-9][0-9]{0,4}$ && "$1" -le 65535 && ( $# == 1 || "$2" == --systemd ) ]] ||
  { echo '用法：probe-admin.sh 回环端口 [--systemd]' >&2; exit 2; }
if [[ $# == 2 ]]; then
  for role in admin crawler process; do
    systemctl is-active --quiet "k-spider-$role.service" ||
      { echo "服务未就绪 k-spider-$role" >&2; exit 1; }
  done
fi
# 禁用用户 curl 配置和代理，拒绝重定向与返回 200 的非健康页。
body=$(curl -q --noproxy '*' -s --max-time 3 -w ':%{http_code}' "http://127.0.0.1:$1/api/health") || body=''
[[ "$body" == Healthy:200 ]] || { echo '管理端或数据库探活失败' >&2; exit 1; }
echo '管理端探活通过'
