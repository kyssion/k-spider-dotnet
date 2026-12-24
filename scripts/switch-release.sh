#!/usr/bin/env bash
# 只切换停机后的应用目录，不操作服务、配置、数据库或历史产物。
set -euo pipefail
fail() { echo "$1" >&2; exit 1; }
# 两端均输出相对路径，按字节排序。重新枚举也能识别清单以外的残留文件。
release_manifest() (
  cd "$1"
  export LC_ALL=C
  local digest=(sha256sum)
  if ! command -v sha256sum >/dev/null 2>&1; then
    digest=(shasum -a 256)
  fi
  [[ -z "$(find . ! -type f ! -type d -print -quit)" ]] || fail "发布目录含链接或特殊文件"
  find . -type f ! -path ./SHA256SUMS -exec "${digest[@]}" {} + | sort
)
if [[ $# == 2 && "$1" == --manifest && "$2" == /* ]]; then
  release_manifest "$2"
  exit
fi
if [[ $# != 2 || "$1" != /* ]]; then
  fail "用法：switch-release.sh 安装根目录绝对路径 版本名或--rollback"
fi
cd "$1"
[[ -d releases && ! -L releases ]] || fail "需要本地 releases 目录"
case "$(uname -s)" in
  Linux) platform=linux; move=(-Tf) ;;
  Darwin) platform=osx; move=(-fh) ;;
  *) fail "暂不支持本机系统" ;;
esac
case "$(uname -m)" in
  x86_64) arch=x64 ;;
  arm64|aarch64) arch=arm64 ;;
  *) fail "暂不支持本机架构" ;;
esac

# current 和 previous 仅允许指向本地的一级版本目录。拒绝覆盖普通文件和真实目录。
for link in current previous; do
  if [[ -L "$link" ]]; then
    [[ "$(readlink "$link")" =~ ^releases/[a-zA-Z0-9][a-zA-Z0-9._-]*$ ]] || fail "非法版本链接 $link"
  elif [[ -e "$link" ]]; then
    fail "$link 不是符号链接"
  fi
done
if [[ "$2" == --rollback ]]; then
  [[ -L previous && -L current ]] || fail "没有可回滚版本"
  target=$(readlink previous)
else
  [[ "$2" =~ ^[a-zA-Z0-9][a-zA-Z0-9._-]*$ ]] || fail "版本名无效"
  target="releases/$2"
fi
# READY 只能说明构建端完成过发布。到达目标机后还需核对传输结果，再改动任一指针。
[[ ! -L "$target" && -f "$target/READY" && "$(cat "$target/READY")" == "$platform-$arch" ]] || fail "目标未就绪或平台不符"
[[ -z "$(find "$target" -type l -print -quit)" ]] || fail "发布目录含符号链接"
require_file() {
  [[ -f "$target/$1" && -s "$target/$1" ]] || fail "发布文件缺失或为空 $1"
}
require_file admin/wwwroot/index.html
for sql in 001_business_tables 002_sys_tables 003_auth_tables; do
  require_file "db/$sql.sql"
done
for role in admin crawler process; do
  entry="$role/k-spider-$role"
  require_file "$entry"
  [[ -x "$target/$entry" ]] || fail "服务入口不可执行 $role"
  for ext in dll deps.json runtimeconfig.json; do
    require_file "$entry.$ext"
  done
  [[ ! -e "$target/$role/appsettings.Development.json" ]] || fail "发布目录含开发配置 $role"
done

for role in admin crawler process; do
  require_file "systemd/k-spider-$role.service"
done
require_file verify-restore.sql
require_file switch-release.sh
[[ -x "$target/switch-release.sh" ]] || fail "切换脚本不可执行"
require_file SHA256SUMS
release_manifest "$target" | cmp -s - "$target/SHA256SUMS" || fail "发布清单不匹配"

# 仅在完整性检查成功后替换指针。重复切换同一版本仍需验证。
stage=$(mktemp -d .switch.XXXXXXXX)
trap 'rmdir "$stage" 2>/dev/null || true' EXIT
if [[ -L current ]]; then
  old=$(readlink current)
  if [[ "$old" == "$target" ]]; then
    echo "当前已是 $target"
    exit 0
  fi
  ln -s "$old" "$stage/previous"
  mv "${move[@]}" "$stage/previous" previous
fi
ln -s "$target" "$stage/current"
mv "${move[@]}" "$stage/current" current
echo "已切换至 $target"
