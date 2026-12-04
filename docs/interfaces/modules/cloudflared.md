# P8 模块 · Cloudflared（cloudflared）

> 上级：`../../stages/P8-桌面整合.md` ｜ 分类：NetworkTunnel ｜ 通用能力见 [02-模块主视图](../02-模块主视图.md)
> 规划模块，尚未以 [ServiceModule] 注册。

## 1. 元数据
- flag：cloudflared
- category：NetworkTunnel
- platforms：Windows / Linux / macOS
- isService：true
- 安装支持：true（继承 InstallableModuleBase）
- 注册状态：**规划中，未注册**（尚未以 [ServiceModule] 声明）

## 2. 功能（页面构成）
| 页面 | 内容 |
|------|------|
| 服务管理 | 通用：启停 / 状态 / PID / 日志定位 / 配置定位 |
| 包管理 | 通用：版本查询 / 安装 / 切换 / 状态徽章 / 进度条 |
| 配置 | 通用：配置文件定位 / 编辑 / 保存 / 重载（占位） |
| 日志 | 通用：日志定位 / 尾部查看（占位） |

## 3. 独特能力（可选）
- 无（默认仅通用能力；站点隧道能力由 `TunnelCoordinator` 承载，不归属本模块页签）

## 4. 验收标准
- 通用页签（服务管理/包管理）可用且复用现有 VM。
- 无独特功能验收要求

## 5. 边界
- 规划模块，尚未以 [ServiceModule] 注册；站点隧道由 `TunnelCoordinator` 托管，本模块页签暂不承载。