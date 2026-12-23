#!/usr/bin/env bash
# 只切换停机后的应用目录，不操作服务、配置、数据库或历史产物。
set -euo pipefail
fail() { echo "$1" >&2; exit 1; }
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
[[ ! -L "$target" && -f "$target/READY" && "$(cat "$target/READY")" == "$platform-$arch" ]] || fail "目标未就绪或平台不符"
for role in admin crawler process; do
  [[ -f "$target/$role/k-spider-$role" && -x "$target/$role/k-spider-$role" ]] || fail "服务入口不可执行 $role"
done
[[ -s "$target/admin/wwwroot/index.html" ]] || fail "控制台入口缺失"

# 单次重命名替换链接，不能先移除线上指针。重复切同一版本时保留回滚点。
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
