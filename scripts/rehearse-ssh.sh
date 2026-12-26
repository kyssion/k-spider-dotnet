#!/usr/bin/env bash
# 将指定平台的包和六份登记夹具送入一次性目录，绝不上传源码树、环境文件或开发配置。
set -euo pipefail
umask 077
transfer=false
if [[ ${1:-} == --transfer-fixture ]]; then transfer=true; shift; fi
[[ $# -ge 2 && $# -le 3 && "$1" != -* && "$2" == /* && -f "$2/READY" ]] ||
  { echo '用法：rehearse-ssh.sh [--transfer-fixture] SSH目标 Linux包绝对路径 [回退包绝对路径]' >&2; exit 2; }
cd "$(dirname "$0")/.."
staging=$(mktemp -d /tmp/k-spider-upload.XXXXXXXX)
trap 'rm -rf -- "$staging"' EXIT
# 校验完整清单后才传输，避免夹带后加的配置文件。目标机切换时再次核对。
stage_package() {
  [[ "$1" == /* && -f "$1/READY" && -f "$1/SHA256SUMS" ]] || return 2
  scripts/switch-release.sh --manifest "$1" | cmp -s - "$1/SHA256SUMS"
  cp -R "$1" "$staging/$2"
}
stage_package "$2" candidate
if [[ $# == 3 ]]; then stage_package "$3" previous; fi
# SSH 日志只保留白名单阶段、断言结果和错误类型。远端无论成功失败均由独立陷阱回收。
report=$(mktemp /tmp/k-spider-ssh-report.XXXXXXXX)
echo "本机诊断记录 $report"
if [[ "$transfer" == true ]]; then bash scripts/lib/transfer-fixture.sh "$staging"; fi
args=(-o ClearAllForwardings=yes)
if [[ -n ${K_SPIDER_SSH_CONFIG:-} ]]; then args+=(-F "$K_SPIDER_SSH_CONFIG"); fi
COPYFILE_DISABLE=1 tar --format=ustar -czf - scripts/{switch-release.sh,lib/{rehearsal.sh,linux-probe.sh}} \
  web/tests/live/fixtures/cancel-task.sql \
  src/k-spider-test/TestData/{stats_policy_list,stats_policy_detail,csrc_policy_list,csrc_policy_detail,ths_article_list_today,ths_article_detail}.html \
  -C "$staging" . |
  ssh "${args[@]}" "$1" 'set -eu
    umask 077
    dir=$(mktemp -d /var/tmp/k-spider-upload.XXXXXXXX)
    trap '\''rm -rf -- "$dir"'\'' EXIT
    cd "$dir"
    tar -xzf -
    bash scripts/lib/linux-probe.sh "$dir/candidate"' 2>&1 |
  awk -v file="$report" '{
    print
    fflush()
    if (/^(发布来源 [a-f0-9]+ (clean|modified)|发布清单 [a-f0-9]+|[a-f0-9]+  \.\/db\/00[123]_[a-z_]+\.sql|跨重启重放回执核对通过|异机夹具恢复与新增加工通过|独立探测收到停机告警并确认恢复|独立实例恢复核对通过 耗时毫秒=[0-9]+ 在途任务已阻断)$/ ||
        /^\[[0-9T:Z-]+\] |^演练失败 |^未就绪 |^(admin|crawler|process) 异常类型 |^已切换至 releases\/(previous|candidate)$|^Linux (aarch64|x86_64)$|^(三类待办、轮转位置与三个进度时间改写均被检出|备份还原、原文与文章比对、恢复后增量复跑通过|恢复后新增原文并加工当前版本通过|空计划可启动，真实计划和在途任务阻断检查通过|恢复副本三服务启动、节点注册、新心跳与重放通过|回退与再升级后均有新心跳，三服务可用)$/)
      print > file
  }'
