# P8 模块 · RabbitMQ（rabbitmq）

> 上级：`../../stages/P8-桌面整合.md` ｜ 分类：CacheAndQueue ｜ 通用能力见 [02-模块主视图](../02-模块主视图.md)

## 1. 元数据
- flag：rabbitmq
- category：CacheAndQueue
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
| 队列管理 | 走 CacheAndQueue 独特扩展位（见下） |

## 3. 独特能力（可选）
- 数据查看 / 队列管理：按 CacheAndQueue 扩展位注入，对接 RabbitMQ 的队列、交换机、消息查看与队列管理。

## 4. 验收标准
- 通用页签（服务管理/包管理）可用且复用现有 VM。
- 队列管理页签随扩展位正确注入，可查看队列/交换机并落地消息。

## 5. 边界
- 仅提供队列/消息查看基础能力；集群镜像队列、vhost 权限、插件管理等留后续。