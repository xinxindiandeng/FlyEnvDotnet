#!/usr/bin/env bash
# 视觉回归门禁：渲染真实界面 → 与基线逐像素比对。
#
#   tools/ui-visual-gate.sh            比对（有差异即非 0 退出）
#   tools/ui-visual-gate.sh --update   重写基线（仅在差异确认为预期改动后）
#   tools/ui-visual-gate.sh --self-test 只跑比对器自证
#
# 为什么需要脚本而不只是一条 dotnet run：
#   1. 本机 PATH 可能缺 /usr/bin（`ls`/`dirname` 全部消失），且缺 TMP 会让 MSBuild
#      退到 C:\WINDOWS 建临时文件而被拒。两件事都在这里纯 shell 内建地兜住，
#      不依赖任何外部命令（否则脚本自己就会成为第一个受害者）。
#   2. 仓库根按脚本位置推导，不依赖调用者的当前目录。
set -euo pipefail

case ":$PATH:" in
  *":/usr/bin:"*) ;;
  *) export PATH="/usr/bin:/bin:$PATH" ;;
esac

# 仓库根 = 本脚本所在目录的上一级（用参数展开，不用 dirname）。
here="${0%/*}"
root="$(cd "$here/.." && pwd)"
cd "$root"

# TMP/TEMP 必须导出：不导出时子进程（MSBuild/dotnet）拿不到，Path.GetTempPath()
# 会回落到 C:\WINDOWS\，构建期报 MSB1025 / UnauthorizedAccessException。
: "${TEMP:=$root/out/tmp}"
: "${TMP:=$TEMP}"
export TEMP TMP
mkdir -p "$TEMP"

echo "[ui-gate] 仓库根：$root"
exec dotnet run --project tools/FlyEnv.Ui.Shots -- "$@"
