#!/usr/bin/env bash
# 构建前端并拷贝产物到 k-spider-admin 的 wwwroot ( admin 托管前端 ; 保留 .gitkeep 占位 )
set -euo pipefail

# 锚定脚本绝对路径 : 本脚本会被 verify.sh 以相对路径调用 , 下面还要 cd 进 web/ ,
# 所有相对路径必须先换算成绝对路径再用
SCRIPT_DIR="$(cd "$(dirname "$0")" && pwd)"
cd "$SCRIPT_DIR/../web"

if ! command -v pnpm >/dev/null 2>&1; then
  echo "错误 : 未安装 pnpm ( 需要 Node 20+ 与 pnpm )" >&2
  exit 1
fi

# 安装失败必须保留错误，避免自动改写刚刚审计的依赖树。
echo "==> 按锁文件安装前端依赖"
pnpm install --frozen-lockfile

echo "==> pnpm build ( tsc 类型检查 + vite 打包 )"
pnpm build

echo "==> 拷贝产物到 src/k-spider-admin/wwwroot"
WWWROOT="$SCRIPT_DIR/../src/k-spider-admin/wwwroot"
mkdir -p "$WWWROOT"
find "$WWWROOT" -mindepth 1 -not -name '.gitkeep' -delete
cp -R dist/. "$WWWROOT"

echo "==> build-web ok"
