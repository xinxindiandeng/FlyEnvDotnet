# P8 模块 · PostgreSQL（postgresql）

> 上级：`../../stages/P8-桌面整合.md` ｜ 分类：DataBaseServer ｜ 通用能力见 [02-模块主视图](../02-模块主视图.md)

## 1. 元数据
- flag：postgresql
- category：DataBaseServer
- platforms：Windows / Linux / macOS
- isService：true
- 安装支持：true（继承 InstallableModuleBase）

## 2. 功能（页面构成）
| 页面 | 内容 |
|------|------|
| 服务管理 | 通用：启停 / 状态 / PID / 日志定位 / 配置定位 |
| 包管理 | 通用：版本查询 / 安装 / 切换 / 状态徽章 / 进度条 |
| 配置 | 通用占位：postgresql.conf 定位 / 编辑 |
| 日志 | 通用占位：日志定位 / 尾部查看 |
| 数据库管理 | 建库 / 建表 / 账号管理（扩展位） |

## 3. 独特能力（可选）
- 数据库管理：创建/删除数据库、建表、角色与权限。

## 4. 验收标准
- 通用页签（服务管理/包管理）可用且复用现有 VM。
- 数据库管理扩展位契约存在。

## 5. 边界
- 数据库管理具体实现留后续；不做表数据浏览编辑。