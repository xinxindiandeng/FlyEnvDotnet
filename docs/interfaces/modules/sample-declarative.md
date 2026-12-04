# P8 模块 · Sample Declarative（sample-declarative）

> 上级：`../../stages/P8-桌面整合.md` ｜ 分类：Other ｜ 通用能力见 [02-模块主视图](../02-模块主视图.md)

## 1. 元数据
- flag：sample-declarative
- category：Other
- platforms：Windows / Linux / macOS
- isService：true
- 安装支持：否（声明式 ServiceModuleBase，仅演示）

## 2. 功能（页面构成）
| 页面 | 内容 |
|------|------|
| 服务管理 | 通用：启停 / 状态 / PID / 日志定位 / 配置定位 |
| 包管理 | 通用：版本查询 / 安装 / 切换 / 状态徽章 / 进度条 |
| 配置 | 通用：配置文件定位 / 编辑 / 保存 / 重载（占位） |
| 日志 | 通用：日志定位 / 尾部查看（占位） |

## 3. 独特能力（可选）
- 无（默认仅通用能力）

## 4. 验收标准
- 通用页签（服务管理/包管理）可用且复用现有 VM。
- 无独特功能验收要求

## 5. 边界
- 演示型零进程声明式模块，仅验证「加声明不改 UI」的可扩展路径；无实际业务能力。