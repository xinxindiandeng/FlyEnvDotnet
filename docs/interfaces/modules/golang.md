# P8 模块 · Go（golang）

> 上级：`../../stages/P8-桌面整合.md` ｜ 分类：Language ｜ 通用能力见 [02-模块主视图](../02-模块主视图.md)

## 1. 元数据
- flag：golang
- category：Language
- platforms：Windows / Linux / macOS
- isService：true
- 安装支持：true（继承 InstallableModuleBase）

## 2. 功能（页面构成）
| 页面 | 内容 |
|------|------|
| 服务管理 | 通用：启停 / 状态 / PID / 日志定位 / 配置定位 |
| 包管理 | 通用：版本查询 / 安装 / 切换 / 状态徽章 / 进度条 |
| 配置 | 通用占位（GOPATH / GOROOT / 环境变量定位与编辑） |
| 日志 | 通用占位（日志定位 / 尾部查看） |
| 模块环境（独特） | 展示 GOPATH / GOROOT 与 GO 环境信息，切换当前 Go 版本 |

## 3. 独特能力（可选）
- 按分类扩展位：Language → 模块环境。新增「模块环境」页签：展示 `go env` 关键项（GOROOT / GOPATH / GOOS / GOARCH），支持在已装版本间切换当前默认版本。
- 安装流程具体落地留后续完善，本期不做安装流程。

## 4. 验收标准
- 通用页签（服务管理/包管理）可用且复用现有 VM。
- 「模块环境」能读取并展示 go 环境信息，版本切换后 `go version` 输出随之变化。

## 5. 边界
- 不做 Go 模块（go.mod）依赖管理界面；不做 goroutine / 性能观测。