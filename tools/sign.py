#!/usr/bin/env python3
"""Windows Authenticode 签名（signtool）。

签名的三件事：主程序/AOT 宿主/安装包。证书不随仓库分发，只从环境变量或参数拿：

    FLYENV_SIGN_PFX             PFX 文件路径（或 FLYENV_SIGN_PFX_B64，由调用方先解码落盘）
    FLYENV_SIGN_PFX_PASSWORD    PFX 密码
    FLYENV_SIGN_THUMBPRINT      证书指纹（用本机证书存储，替代 PFX）

两者都未配置时默认"跳过并退出 0"——本机开发/PR 构建没有证书是常态；
发布流水线用 `--require` 把"没签名"变成硬失败，避免把未签名包发出去。

用法：
    python tools/sign.py out/publish/win-x64 --installer out/installer
    python tools/sign.py app.exe --pfx cert.pfx --password *** --require
    python tools/sign.py app.exe --thumbprint ABCD... --machine-store

退出码：0=已签名或按策略跳过；1=签名/校验失败；2=--require 但无证书；3=找不到 signtool。
"""

from __future__ import annotations

import argparse
import os
import shutil
import subprocess
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent

for _stream in (sys.stdout, sys.stderr):
    _stream.reconfigure(encoding="utf-8", errors="replace")

DEFAULT_TIMESTAMP = "http://timestamp.digicert.com"

MB = 1024 * 1024


def find_signtool(explicit: str | None) -> Path | None:
    if explicit:
        path = Path(explicit)
        return path if path.exists() else None

    for name in ("SIGNTOOL", "SIGNTOOL_PATH"):
        env = os.environ.get(name)
        if env and Path(env).exists():
            return Path(env)

    on_path = shutil.which("signtool")
    if on_path:
        return Path(on_path)

    # Windows SDK 可能不在 C: 盘：WindowsSdkDir 由 SDK 环境脚本设置，优先用它。
    kit_roots = []
    sdk_dir = os.environ.get("WindowsSdkDir")
    if sdk_dir:
        kit_roots.append(Path(sdk_dir) / "bin")
    kit_roots.append(
        Path(os.environ.get("ProgramFiles(x86)", r"C:\Program Files (x86)")) / "Windows Kits" / "10" / "bin")

    for kits in kit_roots:
        if not kits.is_dir():
            continue
        # 目录名是 SDK 版本号：按数值排序取最新，字符串排序会把 10.0.999 排在 10.0.22621 后面。
        def version_key(path: Path) -> tuple[int, ...]:
            try:
                return tuple(int(part) for part in path.name.split("."))
            except ValueError:
                return (0,)

        for arch in ("x64", "x86"):
            matches = sorted(kits.glob(f"*/{arch}/signtool.exe"), key=lambda p: version_key(p.parent.parent), reverse=True)
            if matches:
                return matches[0]
    return None


def expand_inputs(args: list[str], installer_dir: str | None) -> list[Path]:
    """文件原样收；目录收顶层 *.exe（安装包/宿主都在顶层）；`--installer` 收安装包。"""
    files: list[Path] = []
    for raw in args:
        path = Path(raw)
        if path.is_dir():
            files.extend(sorted(path.glob("*.exe")))
        elif path.exists():
            files.append(path)
        else:
            print(f"[sign] 失败：输入不存在：{path}", file=sys.stderr)
            raise SystemExit(1)

    if installer_dir:
        files.extend(sorted(Path(installer_dir).glob("*-setup.exe")))

    # 去重且保持顺序
    seen: set[Path] = set()
    unique = []
    for path in files:
        resolved = path.resolve()
        if resolved not in seen:
            seen.add(resolved)
            unique.append(path)
    return unique


def main() -> int:
    parser = argparse.ArgumentParser(description="Authenticode 签名（signtool）")
    parser.add_argument("inputs", nargs="*", help="待签名文件或目录（目录=顶层 *.exe）")
    parser.add_argument("--installer", default=None, help="安装包目录（收 *-setup.exe）")
    parser.add_argument("--pfx", default=os.environ.get("FLYENV_SIGN_PFX"), help="PFX 路径（默认取环境变量）")
    parser.add_argument("--password", default=os.environ.get("FLYENV_SIGN_PFX_PASSWORD"), help="PFX 密码")
    parser.add_argument("--thumbprint", default=os.environ.get("FLYENV_SIGN_THUMBPRINT"), help="证书指纹")
    parser.add_argument("--machine-store", action="store_true", help="指纹模式使用机器证书存储（/sm）")
    parser.add_argument("--timestamp", default=DEFAULT_TIMESTAMP, help="时间戳服务器")
    parser.add_argument("--require", action="store_true", help="无证书直接失败（发布流水线用）")
    parser.add_argument("--skip-verify", action="store_true", help="跳过签名后的 verify")
    parser.add_argument("--signtool", default=None, help="signtool.exe 路径（默认自动探测）")
    args = parser.parse_args()

    files = expand_inputs(args.inputs, args.installer)
    if not files:
        print("[sign] 失败：没有可签名的文件", file=sys.stderr)
        return 1

    if not args.pfx and not args.thumbprint:
        message = ("未配置签名证书（FLYENV_SIGN_PFX / FLYENV_SIGN_THUMBPRINT），"
                   f"跳过 {len(files)} 个文件的签名")
        if args.require:
            print(f"[sign] 失败：{message}", file=sys.stderr)
            return 2
        print(f"[sign] {message}")
        return 0

    signtool = find_signtool(args.signtool)
    if signtool is None:
        print("[sign] 失败：找不到 signtool.exe（安装 Windows SDK 或设置 SIGNTOOL_PATH）", file=sys.stderr)
        return 3

    if args.pfx and not args.password:
        print("[sign] 失败：给了 PFX 但没有密码（FLYENV_SIGN_PFX_PASSWORD）", file=sys.stderr)
        return 1

    for path in files:
        if args.pfx:
            sign_cmd = [
                str(signtool), "sign",
                "/fd", "SHA256", "/td", "SHA256", f"/tr", args.timestamp,
                "/f", args.pfx, "/p", args.password or "",
                str(path),
            ]
        else:
            sign_cmd = [
                str(signtool), "sign",
                "/fd", "SHA256", "/td", "SHA256", f"/tr", args.timestamp,
                "/sha1", args.thumbprint or "",
            ]
            if args.machine_store:
                sign_cmd.append("/sm")
            sign_cmd.append(str(path))

        print(f"[sign] 签名 {path}")
        # 刻意不回显命令行：PFX 密码在里面（进程列表也能看到，这是 signtool 的固有限制）。
        if subprocess.run(sign_cmd, cwd=ROOT).returncode != 0:
            print(f"[sign] 失败：{path}", file=sys.stderr)
            return 1

        if not args.skip_verify:
            verify_cmd = [str(signtool), "verify", "/pa", "/v", str(path)]
            if subprocess.run(verify_cmd, cwd=ROOT, stdout=subprocess.DEVNULL).returncode != 0:
                print(f"[sign] 失败：签名校验未通过：{path}", file=sys.stderr)
                return 1

    print()
    print("| 文件 | 体积 |")
    print("|---|---|")
    for path in files:
        size = path.stat().st_size / MB
        print(f"| `{path.name}` | {size:.1f} MB |")
    print()
    print(f"[sign] 通过：{len(files)} 个文件已签名")
    return 0


if __name__ == "__main__":
    sys.exit(main())
