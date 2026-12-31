#!/usr/bin/env python3
"""非功能审计汇总：把 metrics.jsonl 渲染成 Markdown 审计表。

为什么单独一个脚本：用例只负责"测到数并落盘"（一行一个 JSON），
汇总/排版放在这里——CI 把输出写进 GITHUB_STEP_SUMMARY，失败时也能从 artifact 重放。
退出码恒为 0：红线判定由 dotnet test 的断言负责，这里只是读数工具（缺文件会明确说明）。
"""

from __future__ import annotations

import json
import sys
from pathlib import Path

# Windows 上 Python 的 stdout 默认是本地代码页（CI runner 是 cp1252）：打印中文表头会直接
# UnicodeEncodeError 崩掉（GitHub Actions 的 bash 带 -e -o pipefail，整步立刻失败）。
# 与 tools/publish.py 同一处理：显式切 UTF-8 并把不可编码字符替换掉。
for _stream in (sys.stdout, sys.stderr):
    _stream.reconfigure(encoding="utf-8", errors="replace")

# 固定分类顺序：与需求里的审计维度一一对应，避免报告顺序随文件写入顺序抖动。
CATEGORY_ORDER = [
    "性能与延迟",
    "线程调度",
    "安全",
    "运行效率",
    "并发",
    "GC 占用与延迟",
    "本地多用户并发",
]


def fmt(value: float, unit: str) -> str:
    if unit in ("B", "B/call", "B/iter"):
        if abs(value) >= 1024 * 1024:
            return f"{value / (1024 * 1024):.2f} MB"
        if abs(value) >= 1024:
            return f"{value / 1024:.1f} KB"
        return f"{value:.0f} B"
    if abs(value) >= 1000:
        return f"{value:,.0f} {unit}".strip()
    if abs(value) >= 1:
        return f"{value:.2f} {unit}".strip()
    return f"{value:.4f} {unit}".strip()


def main() -> int:
    path = Path(sys.argv[1]) if len(sys.argv) > 1 else Path("out/audit-metrics/metrics.jsonl")
    print("## 非功能审计报告")
    print()

    if not path.exists():
        print(f"> 未找到指标文件 `{path}`：用例可能没有执行或全部在记录指标前失败。")
        return 0

    rows = []
    for line in path.read_text(encoding="utf-8").splitlines():
        line = line.strip()
        if not line:
            continue
        try:
            rows.append(json.loads(line))
        except json.JSONDecodeError:
            # 半截行（进程被杀时可能留下）：跳过，不让汇总脚本崩掉。
            continue

    if not rows:
        print(f"> 指标文件 `{path}` 为空：没有任何用例产出度量。")
        return 0

    over = [r for r in rows if not r.get("withinBudget", True)]
    print(f"- 指标条数：**{len(rows)}**")
    print(f"- 超出预算：**{len(over)}**")
    print()

    categories = [c for c in CATEGORY_ORDER if any(r.get("category") == c for r in rows)]
    others = sorted({r.get("category", "未分类") for r in rows} - set(categories))

    for category in categories + others:
        group = [r for r in rows if r.get("category") == category]
        print(f"### {category}（{len(group)} 项指标）")
        print()
        print("| 用例 | 指标 | 实测 | 预算 | 结论 | 说明 |")
        print("| :--- | :--- | ---: | ---: | :---: | :--- |")
        for r in group:
            ok = r.get("withinBudget", True)
            verdict = "PASS" if ok else "FAIL"
            budget_op = "≥" if r.get("higherIsBetter") else "≤"
            detail = str(r.get("detail", "")).replace("|", "/")
            print(
                f"| `{r.get('test', '')}` | `{r.get('metric', '')}` | "
                f"{fmt(float(r.get('value', 0)), str(r.get('unit', '')))} | "
                f"{budget_op} {fmt(float(r.get('budget', 0)), str(r.get('unit', '')))} | "
                f"{verdict} | {detail} |"
            )
        print()

    if over:
        print("### 超出预算的指标")
        print()
        for r in over:
            print(f"- `{r.get('category')}` / `{r.get('test')}` / `{r.get('metric')}` = "
                  f"{fmt(float(r.get('value', 0)), str(r.get('unit', '')))}（预算 {r.get('budget')}）")
    return 0


if __name__ == "__main__":
    sys.exit(main())
