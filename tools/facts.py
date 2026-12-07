#!/usr/bin/env python3
"""仓库事实表：把审计报告里会漂移的数字，变成一条命令的输出。

为什么需要它：同一份审计文档里曾经同时出现模块数 68/70、i18n key 435/436/467、
截图基线 24/38 三套数字——每轮复审都要人工重数一遍，而人工重数必然漂移。
本脚本只做计数与对账，不做判断；文档引用它的输出，CI 每次构建都跑一遍。

用法：
    python tools/facts.py            # Markdown 表格（可直接贴进报告）
    python tools/facts.py --json     # 机器可读，供 CI 或其它脚本消费

退出码：恒为 0。这是"读数"工具，不是门禁——对账不一致会以醒目的行打印出来，
是否阻塞由调用方（CI 步骤 / 契约测试）决定。
"""

from __future__ import annotations

import argparse
import json
import re
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
SKIP_DIRS = {"bin", "obj", ".git", "node_modules", ".vs"}


def walk(pattern: str, base: Path) -> list[Path]:
    """按文件名通配收集文件，跳过构建产物目录（bin/obj 里是同一份文件的副本）。"""
    out: list[Path] = []
    for path in base.rglob(pattern):
        if SKIP_DIRS & set(path.parts):
            continue
        out.append(path)
    return sorted(out)


def read(path: Path) -> str:
    return path.read_text(encoding="utf-8", errors="replace")


def count_lines(paths: list[Path]) -> int:
    return sum(len(read(p).splitlines()) for p in paths)


def collect() -> dict:
    modules_root = ROOT / "src" / "FlyEnv.Modules"
    module_files = walk("*.cs", modules_root)
    module_attrs: list[str] = []
    for path in module_files:
        text = read(path)
        module_attrs.extend(re.findall(r"\[ServiceModule\((.*?)\)\]", text, re.S))

    # 工具型模块（IsService=false）：无参调用只打印用法，进不了"服务总览"。
    tool_modules = sum(1 for a in module_attrs if "IsService = false" in a)

    src_cs = walk("*.cs", ROOT / "src")
    test_cs = walk("*.cs", ROOT / "tests")

    registrar = read(ROOT / "src" / "FlyEnv.Ui" / "Composition" / "PageRegistrar.cs")
    pages = len(re.findall(r'Id = "', registrar))

    packs: dict[str, dict[str, str]] = {}
    for path in walk("*.json", ROOT / "src" / "FlyEnv.Ui" / "Lang"):
        packs[path.stem] = json.loads(read(path))
    key_counts = {code: len(entries) for code, entries in packs.items()}
    zh_keys = set(packs.get("zh-CN", {}))

    # 应用层文案：代码里注册的 app.* 有多少进了语言包（进包的才能被翻译）。
    app_registered = set(re.findall(
        r'StringCatalog\.Register\("(app\.[^"]+)"',
        read(ROOT / "src" / "FlyEnv.Application" / "ApplicationStrings.cs"),
    ))
    app_localized = {k for k in app_registered if k in zh_keys}

    baselines = walk("*.png", ROOT / "tools" / "FlyEnv.Ui.Shots" / "baseline")

    red_lines = 0
    for path in src_cs:
        text = read(path)
        red_lines += len(re.findall(r"\b(TODO|FIXME|HACK|NotImplementedException)\b", text))

    return {
        "modules_total": len(module_attrs),
        "modules_service": len(module_attrs) - tool_modules,
        "modules_tool": tool_modules,
        "profiles": len(walk("PlatformProfile*.json", ROOT / "src")),
        "pages": pages,
        "lang_packs": len(packs),
        "lang_keys_min": min(key_counts.values()) if key_counts else 0,
        "lang_keys_max": max(key_counts.values()) if key_counts else 0,
        "lang_keys_uniform": len(set(key_counts.values())) <= 1,
        "lang_packs_mismatched": sorted(c for c, n in key_counts.items() if n != len(zh_keys)),
        "app_strings_registered": len(app_registered),
        "app_strings_localized": len(app_localized),
        "app_strings_missing": len(app_registered) - len(app_localized),
        "baselines": len(baselines),
        "src_files": len(src_cs),
        "src_lines": count_lines(src_cs),
        "test_files": len(test_cs),
        "test_lines": count_lines(test_cs),
        "red_lines": red_lines,
    }


def as_markdown(f: dict) -> str:
    ratio = f["test_lines"] / f["src_lines"] if f["src_lines"] else 0
    uniform = "全部相等" if f["lang_keys_uniform"] else "**不一致：" + "、".join(f["lang_packs_mismatched"]) + "**"
    lines = [
        "| 项 | 数值 |",
        "|---|---|",
        f"| 模块 | {f['modules_total']}（服务型 {f['modules_service']} + 工具型 {f['modules_tool']}） |",
        f"| 平台档案 | {f['profiles']} 份 |",
        f"| 注册页面 | {f['pages']} |",
        f"| 语言包 | {f['lang_packs']} 个，key {f['lang_keys_min']}–{f['lang_keys_max']}（{uniform}） |",
        f"| 应用层文案 | 注册 {f['app_strings_registered']} 条，已进语言包 {f['app_strings_localized']} 条，"
        f"未本地化 {f['app_strings_missing']} 条 |",
        f"| 截图基线 | {f['baselines']} 张 |",
        f"| 源码 | {f['src_files']} 个 .cs / {f['src_lines']:,} 行 |",
        f"| 测试 | {f['test_files']} 个 .cs / {f['test_lines']:,} 行（测试:源码 ≈ {ratio:.2f} : 1） |",
        f"| 规范红线 | TODO/FIXME/HACK/NotImplemented {f['red_lines']} 处 |",
    ]
    return "\n".join(lines)


def main() -> int:
    parser = argparse.ArgumentParser(description="统计仓库事实（模块/页面/语言包/基线/规模）")
    parser.add_argument("--json", action="store_true", help="输出 JSON 而不是 Markdown 表格")
    args = parser.parse_args()

    try:
        sys.stdout.reconfigure(encoding="utf-8")
    except AttributeError:
        pass

    facts = collect()
    if args.json:
        print(json.dumps(facts, ensure_ascii=False, indent=2))
    else:
        print(as_markdown(facts))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
