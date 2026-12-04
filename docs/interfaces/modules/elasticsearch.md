# P8 模块 · Elasticsearch（elasticsearch）

> 上级：`../../stages/P8-桌面整合.md` ｜ 分类：SearchEngine ｜ 通用能力见 [02-模块主视图](../02-模块主视图.md)

## 1. 元数据
- flag：elasticsearch
- category：SearchEngine
- platforms：Windows / Linux / macOS
- isService：true
- 安装支持：true（继承 InstallableModuleBase）

## 2. 功能（页面构成）
| 页面 | 内容 |
|------|------|
| 服务管理 | 通用：启停 / 状态 / PID / 日志定位 / 配置定位 |
| 包管理 | 通用：版本查询 / 安装 / 切换 / 状态徽章 / 进度条 |
| 配置 | 通用占位：配置文件定位 / 编辑 / 保存 / 重载 |
| 日志 | 通用占位：日志定位 / 尾部查看 |

## 3. 独特能力（可选）
- 无（默认仅通用能力）

## 4. 验收标准
- 通用页签（服务管理/包管理）可用且复用现有 VM。
- 无独特功能验收要求

## 5. 边界
- 不做索引管理、文档操作、DSL 查询等独特功能，留后续。