#!/usr/bin/env python3
"""安装器打包：把 RID 发布目录打成 Windows 安装包（Inno Setup 6）。

为什么单独一条命令：`dotnet publish` 只产出"一个能跑的目录"，用户拿到的必须是
安装包（开始菜单、卸载项、按用户安装）。安装器的输入就是 publish.py 的产物，
因此本脚本只做三件事：校验产物 → 调 ISCC → 校验安装包。

前置：Inno Setup 6（`winget install JRSoftware.InnoSetup` 或 `choco install innosetup`）。
找不到 ISCC 时退出码为 3，并打印本机可用的安装方式——不静默跳过，
否则 CI 上"忘了装 Inno"会表现成一个莫名其妙的红。

用法：
    python tools/installer.py                          # 用现有 out/publish/win-x64
    python tools/installer.py --publish                # 先跑 publish.py 再打包
    python tools/installer.py --version 1.2.3          # 覆盖版本号（默认 1.0.0）
    python tools/installer.py --iscc "C:/.../ISCC.exe" # 显式指定 ISCC

退出码：0=安装包已产出；1=产物缺失/编译失败；2=publish 失败；3=找不到 ISCC。
"""

from __future__ import annotations

import argparse
import os
import re
import shutil
import subprocess
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
ISS = ROOT / "installer" / "FlyEnv.iss"

# 与 publish.py 相同的 stdout 处理：CI runner 是 cp1252，中文输出会直接崩。
for _stream in (sys.stdout, sys.stderr):
    _stream.reconfigure(encoding="utf-8", errors="replace")

REQUIRED_EXES = (
    "FlyEnv.Hosts.Desktop.exe",
    "FlyEnv.Hosts.ModuleHost.exe",
    "FlyEnv.Helper.exe",
)

MB = 1024 * 1024


def find_iscc(explicit: str | None) -> Path | None:
    """按"显式 → 环境变量 → PATH → 常见安装位置"的顺序找 ISCC.exe。"""
    if explicit:
        path = Path(explicit)
        return path if path.exists() else None

    env = os.environ.get("INNO_SETUP_ISCC") or os.environ.get("ISCC")
    if env and Path(env).exists():
        return Path(env)

    on_path = shutil.which("iscc") or shutil.which("ISCC")
    if on_path:
        return Path(on_path)

    candidates = [
        Path(os.environ.get("ProgramFiles(x86)", r"C:\Program Files (x86)")) / "Inno Setup 6" / "ISCC.exe",
        Path(os.environ.get("ProgramFiles", r"C:\Program Files")) / "Inno Setup 6" / "ISCC.exe",
        Path(os.environ.get("LOCALAPPDATA", "")) / "Programs" / "Inno Setup 6" / "ISCC.exe",
        Path(os.environ.get("LOCALAPPDATA", "")) / "Microsoft" / "WinGet" / "Links" / "ISCC.exe",
    ]
    for candidate in candidates:
        if candidate.exists():
            return candidate
    return None


def run(cmd: list[str], what: str) -> None:
    print(f"[installer] {what}")
    result = subprocess.run(cmd, cwd=ROOT)
    if result.returncode != 0:
        print(f"[installer] 失败：{what}（退出码 {result.returncode}）", file=sys.stderr)
        sys.exit(1)


def main() -> int:
    parser = argparse.ArgumentParser(description="Windows 安装包（Inno Setup 6）")
    parser.add_argument("--rid", default="win-x64", help="目标 RID（默认 win-x64；仅支持 win-*）")
    parser.add_argument("--version", default="1.0.0", help="数值版本号（默认 1.0.0）")
    parser.add_argument("--source", default=None, help="发布目录（默认 out/publish/<rid>）")
    parser.add_argument("--out", default=None, help="安装包输出目录（默认 out/installer）")
    parser.add_argument("--publish", action="store_true", help="打包前先运行 publish.py")
    parser.add_argument("--iscc", default=None, help="ISCC.exe 路径（默认自动探测）")
    args = parser.parse_args()

    if not args.rid.startswith("win"):
        print("[installer] 失败：安装器只支持 Windows RID（win-x64 / win-arm64）", file=sys.stderr)
        return 1

    # Inno 的 AppVersion 只接受数字段（1.0.0 / 1.2.3.4）：带 -preview / +build 的
    # semver 会在 ISCC 解析期直接失败，提前拦住并说清楚原因。
    if not re.fullmatch(r"\d+(\.\d+){1,3}", args.version):
        print(f"[installer] 失败：版本号必须是 1.0.0 形式的数字：{args.version}", file=sys.stderr)
        return 1

    # 必须转成绝对路径：ISCC 会把脚本里的相对路径按 .iss 所在目录（installer/）解析，
    # 传 --out out/installer 时安装包会落到 installer/out/installer，随后这里「找不到安装包」
    # 报一个与真实原因无关的错。CI 传的就是相对路径，所以在这里统一归一化。
    source = (Path(args.source) if args.source else ROOT / "out" / "publish" / args.rid).resolve()
    out = (Path(args.out) if args.out else ROOT / "out" / "installer").resolve()

    if args.publish:
        code = subprocess.run([sys.executable, str(ROOT / "tools" / "publish.py"), "--rid", args.rid],
                              cwd=ROOT).returncode
        if code != 0:
            print(f"[installer] 失败：publish.py 退出码 {code}", file=sys.stderr)
            return 2

    missing = [name for name in REQUIRED_EXES if not (source / name).exists()]
    if not source.is_dir() or missing:
        print(f"[installer] 失败：发布目录不完整：{source}", file=sys.stderr)
        for name in missing:
            print(f"  - 缺 {name}", file=sys.stderr)
        print("  先运行：python tools/publish.py --rid " + args.rid, file=sys.stderr)
        return 1

    iscc = find_iscc(args.iscc)
    if iscc is None:
        print("[installer] 失败：找不到 ISCC.exe（Inno Setup 6）", file=sys.stderr)
        print("  安装方式：winget install JRSoftware.InnoSetup", file=sys.stderr)
        print("            或 choco install innosetup -y", file=sys.stderr)
        print("  也可用 --iscc 显式指定路径。", file=sys.stderr)
        return 3

    out.mkdir(parents=True, exist_ok=True)
    setup_base = f"FlyEnv.NET-{args.version}-{args.rid}-setup"
    setup_path = out / f"{setup_base}.exe"
    if setup_path.exists():
        setup_path.unlink()

    run(
        [
            str(iscc),
            f"/DSourceDir={source}",
            f"/DOutputDir={out}",
            f"/DAppVersion={args.version}",
            f"/DSetupBaseName={setup_base}",
            str(ISS),
        ],
        f"ISCC → {setup_path.name}",
    )

    if not setup_path.exists():
        print(f"[installer] 失败：ISCC 退出码为 0 但未产出 {setup_path}", file=sys.stderr)
        return 1

    size = setup_path.stat().st_size
    print()
    print("| 项 | 值 |")
    print("|---|---|")
    print(f"| 安装包 | `{setup_path}` |")
    print(f"| 体积 | {size / MB:.1f} MB |")
    print(f"| 源目录 | `{source}` |")
    print()
    print(f"[installer] 通过：{setup_path.name}（{size / MB:.1f} MB）")
    return 0


if __name__ == "__main__":
    sys.exit(main())
