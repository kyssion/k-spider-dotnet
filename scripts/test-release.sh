#!/usr/bin/env bash
# 在空目录验证版本切换，禁止测试触碰真实的安装目录、数据库或服务。
set -euo pipefail
cd "$(dirname "$0")/.."
root=$(mktemp -d "${TMPDIR:-/tmp}/k-spider-switch.XXXXXXXX")
trap 'rm -rf -- "$root"' EXIT
case "$(uname -s)" in
  Darwin) platform=osx ;;
  Linux) platform=linux ;;
  *) echo "本机不支持版本切换" >&2; exit 1 ;;
esac
case "$(uname -m)" in
  arm64|aarch64) arch=arm64 ;;
  x86_64) arch=x64 ;;
  *) echo "未支持的测试架构" >&2; exit 1 ;;
esac

# 固定目录结构，缺件测试使用真实基线和单元。应用入口只做文件检查，不执行。
package="$root/releases/v1"
mkdir -p "$package/admin/wwwroot" "$package/db" "$package/systemd"
cp db/00[123]_*.sql "$package/db/"
cp deploy/k-spider-*.service "$package/systemd/"
cp deploy/verify-restore.sql scripts/switch-release.sh "$package/"
echo "$platform-$arch" > "$package/READY"
echo index > "$package/admin/wwwroot/index.html"
for role in admin crawler process; do
  mkdir -p "$package/$role"
  entry="$package/$role/k-spider-$role"
  for file in "$entry" "$entry.dll" "$entry.runtimeconfig.json" "$entry.deps.json"; do
    echo fixture > "$file"
  done
  chmod +x "$entry"
done
echo runtime > "$package/crawler/libhostpolicy.dylib"
echo javascript > "$package/admin/wwwroot/app.js"
scripts/switch-release.sh --manifest "$package" > "$package/SHA256SUMS"
cp -R "$package" "$root/releases/v2"
cp -R "$package" "$root/releases/broken"

switch_version() { scripts/switch-release.sh "$root" "$1"; }
assert_links() {
  [[ "$(readlink "$root/current")" == "releases/$1" && "$(readlink "$root/previous")" == "releases/$2" ]]
}
reject_switch() {
  if switch_version "$1" > "$root/result" 2>&1; then
    echo "错误接受了 $1" >&2
    exit 1
  fi
  assert_links v2 v1
}
switch_version v1
[[ ! -L "$root/previous" ]]
switch_version v2
switch_version v2
assert_links v2 v1
reject_switch ../v1
broken="$root/releases/broken"
for file in READY SHA256SUMS crawler/libhostpolicy.dylib admin/wwwroot/app.js admin/k-spider-admin.dll admin/wwwroot/index.html crawler/k-spider-crawler.deps.json \
            process/k-spider-process.runtimeconfig.json db/002_sys_tables.sql systemd/k-spider-process.service \
            verify-restore.sql switch-release.sh; do
  mv "$broken/$file" "$root/removed"
  reject_switch broken
  mv "$root/removed" "$broken/$file"
done
# 等长改写、额外文件和清单损坏不能通过入口检查蒙混过关。
echo JAVASCRIPT > "$broken/admin/wwwroot/app.js"
reject_switch broken
cp "$package/admin/wwwroot/app.js" "$broken/admin/wwwroot/app.js"
echo stale > "$broken/extra"
reject_switch broken
mv "$broken/extra" "$root/extra"
echo corrupt > "$broken/SHA256SUMS"
reject_switch broken
cp "$package/SHA256SUMS" "$broken/SHA256SUMS"
chmod -x "$broken/crawler/k-spider-crawler"
reject_switch broken
chmod +x "$broken/crawler/k-spider-crawler"
ln -s "$package" "$broken/other"
reject_switch broken
unlink "$broken/other"
echo config > "$broken/admin/appsettings.Development.json"
reject_switch broken

# 回滚也要先验包。损坏的上一版不能挤掉当前可运行版本。
mv "$package/crawler/libhostpolicy.dylib" "$root/library"
reject_switch --rollback
mv "$root/library" "$package/crawler/libhostpolicy.dylib"
mv "$package/admin" "$root/missing"
reject_switch --rollback
mv "$root/missing" "$package/admin"
switch_version --rollback
assert_links v1 v2
echo '版本切换、重复切换、缺件拒绝与回滚检查通过'
