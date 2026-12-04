# P8 模块 · Caddy（caddy）

> 上级：`../../stages/P8-桌面整合.md` ｜ 分类：WebServer ｜ 通用能力见 [02-模块主视图](../02-模块主视图.md)

## 1. 元数据
- flag：caddy
- category：WebServer
- platforms：Windows / Linux / macOS
- isService：true
- 安装支持：true（继承 InstallableModuleBase）

## 2. 功能（页面构成）
| 页面 | 内容 |
|------|------|
| 服务管理 | 通用：启停 / 状态 / PID / 日志定位 / 配置定位 |
| 包管理 | 通用：版本查询 / 安装 / 切换 / 状态徽章 / 进度条 |
| 配置 | Caddyfile 定位 / 编辑 / 保存 / 重载 |
| 日志 | 通用：日志定位 / 尾部查看 |
| 站点/Vhost | 站点路由与反向代理配置（扩展位） |

## 3. 独特能力（可选）
- 站点/Vhost 配置：站点路由、反向代理、自动 HTTPS。
- 配置重载：Caddyfile 改动后热加载生效。

## 4. 验收标准
- 通用页签（服务管理/包管理）可用且复用现有 VM。
- 站点/Vhost 扩展位契约存在；配置重载入口可用。

## 5. 边界
- 站点/Vhost 具体实现留后续；自动 HTTPS 证书由 Caddy 内建处理。