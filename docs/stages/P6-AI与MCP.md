# FlyEnv.NET 阶段开发手册 · P6 AI 与 MCP

> 前置：P5 ✅ ｜ 阶段拆分 v2.2 P6 ｜ 周期 4–5 周 ｜ 优先级 Should
> 里程碑：MCP 18 工具 + 管控审计 + AOT/JIT 兜底；MCP 工具与扩展 Broker 经过沙箱策略

---

## 1. 目标与范围

**做**：MCP Server（X3，官方 SDK）+ 复刻原版 18 工具 + 1 健康候选 + 扩展工具贡献 + 管控面（A13）+ 速率/审计 + AI 编码 CLI 模块（M1-AI）。**P0 Spike S-3 若未通过 → 本阶段必须独立 JIT 进程部署（不得污染 UI Host）**。

**不做**：Docker 无头 MCP（P7）。

## 2. 模块规格（细化）

### 2.1 X3 MCP Server

【关键变量】`ToolRegistry`（锁）、`RateLimiter`（per-client 令牌桶）、`ClientAuthTable`（A13 同步）
【关键方法】
```csharp
Task StartAsync(McpTransport t, ct); Task StopAsync(ct);
Task<CallToolResult> CallToolAsync(string name, JsonElement args, McpClientId client, ct); // 写工具过 A13
```
传输：stdio + HTTP/SSE（默认 `127.0.0.1` + Bearer）；写工具默认关闭、UI 显式授权；凭据类响应按授权裁剪；全部写操作审计（A9）。

### 2.2 MCP 工具规格表（19 个，参数→行为→权限）

| # | 工具 | 权限 | 行为要点 |
| :--- | :--- | :--- | :--- |
| 1 | list_services | R | 全部模块已安装版本 + 运行态 |
| 2 | service_status | R | 单模块只读状态 |
| 3 | list_sites | R | 站点列表 |
| 4 | get_database_connection_info | R* | 连接事实；凭据字段按授权裁剪（*） |
| 5 | resolve_site_runtime | R | root/运行时/PHP 选择 |
| 6 | get_service_exec_info | R | bin/config/log 路径 |
| 7 | resolve_site_urls | R | 别名/SSL/反代 URL |
| 8 | get_managed_file_map | R | env/config/log/cert 分组路径 |
| 9 | list_log_files | R | {name,path,exists} |
| 10 | list_config_files | R | {name,path,exists} |
| 11 | list_online_versions | R | 可下载版本（A16） |
| 12 | start_service | W | 经 A3 单飞 |
| 13 | stop_service | W | 经 A3 |
| 14 | restart_service | W | 经 A3 |
| 15 | create_site | W | A15 全流程 |
| 16 | update_site | W | 增量更新 |
| 17 | delete_site | W | hosts 还原 |
| 18 | install_service | W | A16 下载+校验+登记（不自动启动） |
| 19 | get_service_health | R | 健康矩阵（A7 数据面） |

### 2.3 A13 管控面 + A9 审计 + M1-AI + 沙箱 Broker

| 模块 | 交付要点 |
| :--- | :--- |
| A13 | 策略锁定（locked key）、权限撤销（触发重握手）、扩展 Kill Switch、MCP 客户端注册/吊销、主体×操作矩阵（默认拒绝） |
| A9 | MCP 写操作审计 + 查询接口；凭据脱敏 |
| M1-AI | ClaudeCode/Codex/OpenCode/Kimi/Antigravity/CopilotCli：安装/登录（OAuth 经 I4）/环境注入 |
| SandboxBroker | MCP 工具与扩展 Broker 调用过沙箱策略（S1/S2 门禁） |

## 3. 实施顺序

```
1 X3 接入（SDK 传输/工具注册/速率/凭据裁剪）——依 P0 S-3 结论选 AOT 或 JIT 形态
2 只读工具 11 个（R）→ 写工具 7 个（W，过 A13）
3 A13 管控面 + 审计 + 客户端授权管理
4 扩展工具贡献（IMcpToolContribution，经 A10 汇总）
5 M1-AI 模块（AI 编码 CLI）
6 SandboxBroker 门禁
```

## 4. 验收清单

1. 19 工具在 stdio 传输下对 Claude Code/Codex 实测可用。
2. 只读默认开放；写工具默认关闭、UI 显式授权后可用。
3. 扩展贡献工具授权后出现；权限不足自动摘除。
4. 速率限制：高频循环被限流并告警。
5. 凭据裁剪：`get_database_connection_info` 对未授权客户端不返回密码。
6. 客户端吊销：吊销后立即拒绝（HTTP 实测）。
7. MCP 与 UI 启停状态一致（同一 A3，双向广播）。
8. 全部 MCP 写操作入审计，诊断中心可查。
9. Kill Switch：禁用外置扩展 → MCP 工具/模块即时摘除 → 重启后仍禁用。
10. MCP Server AOT 验证：SDK 不可 AOT → 独立 JIT 进程（验收同一套）。

## 5. DoD

架构 §16 行为全部实测；AI 客户端可完整管理本地环境；管控/审计闭环；MCP 与扩展 Broker 过沙箱门禁。

## 6. 常见坑

- ⚠️ 写工具默认开放 → 必须关闭 + 显式授权（安全红线）。
- ⚠️ MCP 直调模块绕过 A3 → 与 UI 启停竞态，必走仲裁。
- ⚠️ 凭据泄漏进工具返回 → 裁剪 + 审计脱敏。
- ⚠️ SDK AOT 结论不明即合入 → 依 P0 S-3 记录。

## 7. 自测命令

```bash
dotnet test -c Release --filter "Category=Mcp"
# 手动：Claude Code 连接 → list_services → start_service(授权后) → 吊销客户端 → 拒绝
```
