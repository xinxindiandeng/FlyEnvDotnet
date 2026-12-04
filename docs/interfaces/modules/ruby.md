# P8 模块 · Ruby（ruby）

> 上级：`../../stages/P8-桌面整合.md` ｜ 分类：Language ｜ 通用能力见 [02-模块主视图](../02-模块主视图.md)

## 1. 元数据
- flag：ruby
- category：Language
- platforms：Windows / Linux / macOS
- isService：true
- 安装支持：true（继承 InstallableModuleBase）

## 2. 功能（页面构成）
| 页面 | 内容 |
|------|------|
| 服务管理 | 通用：启停 / 状态 / PID / 日志定位 / 配置定位 |
| 包管理 | 通用：版本查询 / 安装 / 切换 / 状态徽章 / 进度条 |
| 配置 | 通用占位（GEM_HOME / 环境变量定位与编辑） |
| 日志 | 通用占位（日志定位 / 尾部查看） |
| gem 环境（独特） | 列出已装 gem，展示 gem 环境信息，切换当前 Ruby 版本 |

## 3. 独特能力（可选）
- 按分类扩展位：Language → gem 环境。新增「gem 环境」页签：展示 `gem env` 关键项（GEM_HOME / GEM_PATH），列出已安装 gem 清单，支持在已装 Ruby 版本间切换。
- 安装流程具体落地留后续完善，本期不做安装流程。

## 4. 验收标准
- 通用页签（服务管理/包管理）可用且复用现有 VM。
- 「gem 环境」能列出 gem 清单与环境信息，版本切换后 `ruby -v` 随之变化。

## 5. 边界
- 不做 gem install / 卸载（仅展示既有安装结果）；不做 Bundler 项目依赖管理。