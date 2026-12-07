#!/usr/bin/env python3
"""发布打包：把「能跑的自包含目录」做成一条命令。

为什么需要它：`dotnet publish` 单跑 Desktop 会漏两件事，且都不会报错——
1. **ModuleHost / Helper 是 AOT 独立可执行文件**，被 ProjectReference 引用时只复制 dll，
   不产出 exe。部署包缺 exe 时，运行期会退化成 `dotnet <dll>`：开发机看不出来，
   用户机器没装 .NET 就表现为「装好了但模块全起不来」。
2. **原生库的 pdb**（libSkiaSharp.pdb 80 MB、libHarfBuzzSharp.pdb 20 MB）会被一起发布，
   体积翻倍且对用户毫无用处。

本脚本：publish → 补齐原生宿主 → 剥原生 pdb → 报体积表 → 校验产物完整性。
校验失败即非零退出（这是门禁，不是读数工具）。

用法：
    python tools/publish.py                     # win-x64 完整打包（需要 MSVC 才能 AOT）
    python tools/publish.py --skip-aot          # 本机没装 C++ 工具链时：只打 Desktop
    python tools/publish.py --rid linux-x64 --out out/publish/linux-x64
    python tools/publish.py --budget-mb 200     # 覆盖体积预算（默认 win-x64 180 MB）

退出码：0=产物齐全且在预算内；1=缺文件/超预算；2=构建失败。
"""

from __future__ import annotations

import argparse
import shutil
import subprocess
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent

# Windows 上 Python 的 stdout 默认是本地代码页（CI runner 是 cp1252）：
# 打印中文/箭头会直接 UnicodeEncodeError 崩掉，而且报错位置看起来像"打包失败"。
# 显式切 UTF-8 并把不可编码字符替换掉——日志编码不该让门禁红。
for _stream in (sys.stdout, sys.stderr):
    _stream.reconfigure(encoding="utf-8", errors="replace")

DESKTOP = "src/FlyEnv.Hosts.Desktop/FlyEnv.Hosts.Desktop.csproj"
MODULE_HOST = "src/FlyEnv.Hosts.ModuleHost/FlyEnv.Hosts.ModuleHost.csproj"
HELPER = "src/FlyEnv.Helper/FlyEnv.Helper.csproj"

# 需要随包分发的原生宿主（AOT 产物；缺了就只能退化成 dotnet + dll）
NATIVE_HOSTS = ("FlyEnv.Hosts.ModuleHost", "FlyEnv.Helper")

# 原生库的调试符号：发布包里没有任何用处，却占掉一半体积。
NATIVE_PDB_PREFIXES = ("libSkiaSharp", "libHarfBuzzSharp")

MB = 1024 * 1024


def run(cmd: list[str], what: str) -> None:
    print(f"[publish] {what}")
    result = subprocess.run(cmd, cwd=ROOT)
    if result.returncode != 0:
        print(f"[publish] 失败：{what}（退出码 {result.returncode}）", file=sys.stderr)
        sys.exit(2)


def snapshot_lock_files() -> dict[Path, bytes]:
    """记下所有 packages.lock.json 的内容。

    为什么必须记：`dotnet publish -r <rid>` 是 RID 还原，NuGet 会把锁文件改写成
    带 `net10.0/<rid>` 段的新格式（version 1 → 2）。CI 的 `--locked-mode` 依赖这份文件，
    一次本地打包就能把它带偏——上一轮 Linux 腿的 NU1004 就是这么来的。
    用 `-p:RestorePackagesWithLockFile=false` 挡不住（锁文件存在时报 NU1005），
    所以只能在打包前后自己还原。
    """
    return {p: p.read_bytes() for p in ROOT.glob("src/**/packages.lock.json")}


def restore_lock_files(snapshot: dict[Path, bytes]) -> int:
    changed = 0
    for path, content in snapshot.items():
        if path.read_bytes() != content:
            path.write_bytes(content)
            changed += 1
    return changed


def publish(project: str, rid: str, out: Path, extra: list[str]) -> None:
    run(
        [
            "dotnet", "publish", project,
            "-c", "Release",
            "-r", rid,
            "--self-contained", "true",
            "-o", str(out),
            *extra,
        ],
        f"publish {Path(project).name} → {out}",
    )


def exe_name(name: str, rid: str) -> str:
    return name + ".exe" if rid.startswith("win") else name


def strip_native_pdbs(out: Path) -> int:
    removed = 0
    for path in out.glob("*.pdb"):
        if path.name.startswith(NATIVE_PDB_PREFIXES):
            removed += path.stat().st_size
            path.unlink()
    return removed


def size_report(out: Path, top: int = 8) -> int:
    files = [p for p in out.rglob("*") if p.is_file()]
    total = sum(p.stat().st_size for p in files)
    print()
    print("| 项 | 值 |")
    print("|---|---|")
    print(f"| 目录 | `{out}` |")
    print(f"| 文件数 | {len(files)} |")
    print(f"| 总体积 | {total / MB:.1f} MB |")
    print()
    print("| 最大文件 | 体积 |")
    print("|---|---|")
    for path in sorted(files, key=lambda p: p.stat().st_size, reverse=True)[:top]:
        print(f"| `{path.name}` | {path.stat().st_size / MB:.1f} MB |")
    return total


def _build(args: argparse.Namespace, out: Path) -> int:
    """打包主体：publish → 收原生宿主 → 剥 pdb → 体积表 → 门禁。"""
    publish(DESKTOP, args.rid, out, [])

    if args.skip_aot:
        print("[publish] 警告：跳过原生宿主（--skip-aot）——产物缺少 "
              f"{'、'.join(exe_name(n, args.rid) for n in NATIVE_HOSTS)}，"
              "运行期会退化成 dotnet + dll，只能用于本机验证。", file=sys.stderr)
    else:
        # AOT 宿主先各自发布到临时目录，再把 exe 收进发布包：
        # 直接 Publish 整个解决方案不会为被引用的 AOT 工程产出 exe（SDK 只复制 dll）。
        staging = ROOT / "out" / "publish" / f".aot-{args.rid}"
        for project in (MODULE_HOST, HELPER):
            publish(project, args.rid, staging, [])
        for name in NATIVE_HOSTS:
            produced = staging / exe_name(name, args.rid)
            if not produced.exists():
                print(f"[publish] 失败：AOT 宿主未产出 {produced.name}", file=sys.stderr)
                return 1
            shutil.copy2(produced, out / produced.name)
            print(f"[publish] 收进原生宿主 {produced.name}（{produced.stat().st_size / MB:.1f} MB）")
        shutil.rmtree(staging, ignore_errors=True)

    removed = strip_native_pdbs(out)
    if removed:
        print(f"[publish] 剥掉原生库 pdb：{removed / MB:.1f} MB")

    total = size_report(out)

    # ---- 产物完整性（这才是门禁：体积小但缺文件等于发不出去）----
    missing = [p for p in [out / exe_name("FlyEnv.Hosts.Desktop", args.rid)] if not p.exists()]
    if not args.skip_aot:
        missing += [out / exe_name(n, args.rid) for n in NATIVE_HOSTS
                    if not (out / exe_name(n, args.rid)).exists()]

    if missing:
        print("\n[publish] 失败：缺少必需文件", file=sys.stderr)
        for path in missing:
            print(f"  - {path.name}", file=sys.stderr)
        return 1

    budget = args.budget_mb * MB
    if total > budget:
        print(f"\n[publish] 失败：总体积 {total / MB:.1f} MB 超出预算 {args.budget_mb:.0f} MB",
              file=sys.stderr)
        return 1

    print(f"\n[publish] 通过：{total / MB:.1f} MB（预算 {args.budget_mb:.0f} MB）")
    return 0


def main() -> int:
    parser = argparse.ArgumentParser(description="发布打包（自包含 + 原生宿主 + 体积门禁）")
    parser.add_argument("--rid", default="win-x64", help="目标 RID（默认 win-x64）")
    parser.add_argument("--out", default=None, help="输出目录（默认 out/publish/<rid>）")
    parser.add_argument("--skip-aot", action="store_true",
                        help="跳过原生宿主（本机没装 MSVC 时用；产物不完整，会明确警告）")
    parser.add_argument("--budget-mb", type=float, default=180.0,
                        help="体积预算（MB，默认 180）")
    args = parser.parse_args()

    out = Path(args.out) if args.out else ROOT / "out" / "publish" / args.rid
    if out.exists():
        shutil.rmtree(out)
    out.mkdir(parents=True, exist_ok=True)

    # 打包前后锁文件必须一致：RID 还原会改写它，而 CI 的 --locked-mode 依赖原样。
    locks = snapshot_lock_files()
    try:
        code = _build(args, out)
    finally:
        reverted = restore_lock_files(locks)
        if reverted:
            print(f"[publish] 已还原 {reverted} 份被 RID 还原改写的 packages.lock.json")
    return code


if __name__ == "__main__":
    sys.exit(main())
