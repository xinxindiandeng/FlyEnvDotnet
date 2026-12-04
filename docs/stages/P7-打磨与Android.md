# FlyEnv.NET 阶段开发手册 · P7 打磨与 Android

> 前置：P6 ✅ ｜ 阶段拆分 v2.2 P7 ｜ 周期 滚动 ｜ 优先级 Could（Android 为实验性路线，不阻塞发布）
> 里程碑：工具箱 40+、Chaos 全量、三平台打包发布、差分更新、Android 实验性 Spike

---

## 1. 目标与范围

**做**：工具箱 40+（X4，按 P12 复用实现）、托盘完善与系统通知、Docker 无头（H2/X5，若未提前）、性能预算回归、Chaos 全矩阵、E2E、三平台打包（MSI/DMG/DEB/RPM + 签名公证 + 差分更新源）、Android 实验性宿主（H5）。

**不做**：Android 上系统服务类模块（能力裁剪，属设计内）；Android 不阻塞 RC 发布。

## 2. 模块规格（细化）

### 2.1 X4 工具箱 40+（对应原版，实现方式按 P12 复用）

| 类 | 工具（节选） | 实现方式（复用） |
| :--- | :--- | :--- |
| 编码/转换 | Base64 字符串/文件、URL 编解码、HTML 转义、JSON 格式化/转换、时间戳↔日期 | BCL `Convert/HttpUtility/System.Text.Json` |
| 密码/加密 | 哈希 MD5/SHA1/SHA256、RSA 密钥、AES、Token 生成 | `System.Security.Cryptography` |
| Web | WebSocket/SSE 测试、请求计时、HTTP 状态码速查 | `ClientWebSocket`/`HttpClient`（.NET 10 WebSocketStream） |
| 开发 | 正则测试/速查、Diff、代码格式化、代码库/Git 速查、PHP 混淆 | `[GeneratedRegex]`；Diff 用既有库；其余展示型 |
| 网络 | PortKill、进程查杀、系统环境、MIME 速查、WiFi 二维码 | I1；`MimeTypes`（已引入）；QR 用既有库 |
| 数学/测量 | Chmod 计算器、文件信息、图片压缩、BOM 清理 | BCL + SharpCompress/既有图像库 |
| 其他 | Cron 解析（X8 复用）、JWT、Keycode、QR 生成 | JWT 既有库或自研（P12 排查）；Cron 复用 X8 |
| 自定义 | 用户自定义工具 | declarative/script 扩展 |

**每个工具 = ViewModel + 视图**，经 AppToolStore 等价机制注册（源生成目录）；与模块解耦。

### 2.2 Docker 无头（若未提前交付）

H2（ASP.NET Core Slim + AOT 镜像 <80MB，REST+SignalR）+ X5（WASM 复用 ViewModel）+ 容器内多进程（Server+ModuleHost）+ 平台能力裁剪（隐藏托盘/hosts/系统定时任务）+ 多架构 manifest + 冗余审计。

### 2.3 Android 实验性（H5）+ 打包发布

| 项 | 内容 |
| :--- | :--- |
| H5 | Avalonia Mobile + Mono AOT；模块白名单（语言运行时/工具箱/编辑器）；无 Helper；仅应用内环境通道（§8.6 ①/②/④） |
| 打包 | MSI（WixSharp）/ DMG（签名+公证）/ DEB/RPM / 容器镜像；Velopack 差分更新源；包内容冗余审计（§架构24.4） |
| 回归 | 性能预算（§架构4.4 逐项 CI）；Chaos 全矩阵；E2E 主路径自动化 |

## 3. 实施顺序

```
1 工具箱 40+（脚本扩展优先，复用实现）
2 托盘完善 + 系统通知
3 Docker 无头（如未交付）+ 镜像冗余审计
4 性能预算回归 + Chaos 全矩阵 + E2E
5 三平台打包 + 签名公证 + 差分更新源
6 Android Spike（H5 + 白名单）
```

## 4. 验收清单

1. 工具箱 40+ 可用（脚本扩展加载/热更无碍）。
2. 性能预算全达标（§架构4.4 逐项 CI 基准）。
3. Chaos 全矩阵通过（杀 ModuleHost/杀服务/断网/配置写坏/日志洪流/僵死/更新中断）。
4. 三平台安装包安装卸载干净（无残留文件与注册表项）；MSI/DMG 签名公证成功。
5. 差分更新：旧版本升级下载量显著小于全量（manifest 增量校验）。
6. E2E 主路径：安装模块→建站点→启停→监控→热更→MCP 全链路自动化通过。
7. 安全基础项：管道对等校验/凭据 Vault/模板转义/shim 防篡改渗透用例通过。
8. Docker：镜像 <80MB 过冗余审计；WASM 前端可操作（若本阶段交付）。
9. Android：APK 安装→语言运行时模块安装/执行/环境注入（应用内通道）——实验性里程碑。

## 5. DoD

RC 版本产出；P0–P7 验收清单全绿存档；Android 实验性结论记录（不阻塞发布）。

## 6. 常见坑

- ⚠️ 工具手写等价 BCL → P12 拦截（FLY1201）。
- ⚠️ 打包引入跨平台冗余文件 → 冗余审计门禁（平台异物检测）。
- ⚠️ 性能回归仅人工 → 全部 CI 基准化。

## 7. 自测命令

```bash
dotnet test -c Release              # 全量 + E2E
dotnet publish ... -c Release       # 全 RID + 容器
# 包审计脚本（§架构24.4 规则）+ SBOM + 签名验证
```
