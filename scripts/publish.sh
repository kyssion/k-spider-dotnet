#!/usr/bin/env bash
# 将同一次构建的前端、服务和数据库基线放入全新目录，避免旧版本资源混入。
set -euo pipefail

if [[ $# -ne 2 || ! "$1" =~ ^[a-z0-9]+(-[a-z0-9]+)+$ || "$2" != /* ]]; then
  echo "用法：./scripts/publish.sh 运行时标识 新建目录绝对路径" >&2
  exit 2
fi

rid="$1"
output="$2"
cd "$(dirname "$0")/.."
# 不覆盖已有版本。中途失败时保留原始构建输出，标记和完整清单同时有效才可部署。
# 限制在源码目录之外，防止 web 构建清空输出目录或 SDK 递归包含发布产物。
parent=$(cd "$(dirname "$output")" && pwd -P)
case "$parent/" in
  "$(pwd -P)/"*) echo "发布目录必须位于仓库之外" >&2; exit 2 ;;
esac
mkdir "$output"
bash scripts/build-web.sh
for service in admin crawler process; do
  name="k-spider-$service"
  target="$output/$service"
  dotnet publish "src/$name/$name.csproj" -c Release -r "$rid" --self-contained true -o "$target" --nologo
  if [[ -f "$target/appsettings.Development.json" ]]; then
    echo "发布中止，$service 含开发配置" >&2
    exit 1
  fi
  if [[ ! -s "$target/$name" && ! -s "$target/$name.exe" ]]; then
    echo "发布中止，缺少 $service 入口" >&2
    exit 1
  fi
done
if [[ ! -s "$output/admin/wwwroot/index.html" ]]; then
  echo "发布中止，控制台入口缺失" >&2
  exit 1
fi
mkdir "$output/db" "$output/systemd"
cp deploy/k-spider-*.service "$output/systemd/"
cp deploy/verify-restore.sql scripts/switch-release.sh scripts/probe-admin.sh "$output/"
# 未提交的工作区必须明确标出，不能把它的产物冒充为已提交版本。实际包由清单摘要唯一定位。
commit=$(git rev-parse --verify HEAD)
state=clean
if [[ -n $(git status --porcelain --untracked-files=normal) ]]; then state=modified; fi
printf '%s %s\n' "$commit" "$state" > "$output/SOURCE"
cp db/001_business_tables.sql db/002_sys_tables.sql db/003_auth_tables.sql "$output/db/"
printf '%s\n' "$rid" > "$output/READY"
scripts/switch-release.sh --manifest "$output" > "$output/SHA256SUMS"
[[ -s "$output/SHA256SUMS" ]] || exit 1
echo "自包含发布完成 $output"
