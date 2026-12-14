# 商店遍历证据（2026-12-07，Windows 本机）

## 1. 运行环境与命令

| 项 | 值 |
|---|---|
| 日期 | 2026-12-07 19:43–20:42（小批） |
| 主机 | Windows 10.0.26300 x64，C: 可用 ~234 GB |
| 二进制 | `src/FlyEnv.Cli/bin/Release/net10.0/flyenv.exe`（Release；构建点早于同日 `WriteJsonl` 去 BOM 修改） |
| 运行目录 | `FLYENV_RUNPATH=C:/flyenvsweep`（ASCII 路径，规避 GBK 控制台与中文路径问题） |
| 下载镜像 | `FLYENV_GITHUB_MIRRORS=https://ghfast.top/;https://gh-proxy.com/`（仅对 GitHub 托管地址生效，先直连后镜像） |
| 命令 | `flyenv store sweep --only-small --small 3 --disk-mb 3000 --json C:/flyenvsweep/sweep-small-2026-12-07.jsonl` |
| 退出码 | 1（存在 `isDefect=true`，门禁语义正确） |

`outcome` 枚举：0=Passed 1=NoVersion 2=InstallFailed 3=StartFailed 4=ProbeFailed 5=SkippedNoDisk 6=SkippedManual 7=Canceled。

## 2. 汇总（56 个有版本目标，69 模块中 13 个大体积被 `--only-small` 排除）

| 结果 | 数量 | 模块 |
|---|---|---|
| **Passed** | **21** | apache, bun, caddy, composer, consul, deno, erlang, etcd, frankenphp, mailpit, memcached, minio, mkcert, nginx, node, php, postgresql, qdrant, redis, ruby, zincsearch |
| InstallFailed | 5 | golang, gradle, neo4j, python, tomcat（**全部为网络原因**，见 §3） |
| NoVersion | 26 | adguardhome, antigravity, claudecode, clickhouse, cloudflared, codex, copilotcli, docker, dotnet, emqx, flutter, frpc, frps, ftpsrv, git, hermes, httpserver, kimi, n8n, nacos, opencode, podman, pureftpd, solr, temporalcli, typesense |
| SkippedManual | 4 | cliproxyapi, numa, rabbitmq, roadrunner（需外部依赖/用户配置，按设计只验证安装解压） |

机器可读数据：本目录 `sweep-small.jsonl`（已去 BOM；字段 `flag/version/outcome/passed/isDefect/elapsedMs/detail/ports/bytes`）。

## 3. 五个 InstallFailed 的证据与归类：网络，不是模块缺陷

| 模块 | 失败详情 | 独立探测（同日 20:0x–20:4x，curl） | 结论 |
|---|---|---|---|
| golang | `The SSL connection could not be established` | `https://go.dev/dl/go1.27.4.windows-amd64.zip` → 连接超时（code 000） | 直连被墙/超时；非 GitHub 地址，镜像不覆盖 |
| gradle | 连接 github.com:443 失败 | `services.gradle.org/...` 返回 **307** → `Location: https://github.com/gradle/...`；github.com 直连超时（000）；`ghfast.top` 对非 GitHub 原始地址返回 403，但对**跳转后**的 GitHub 地址返回 206 | 跳转到 GitHub；镜像改写发生在跳转前，覆盖不到（已知缺口，见 §5） |
| neo4j | `HTTP 403` | `dist.neo4j.org/neo4j-community-2026.10.2-windows.zip` → CloudFront **403** | 上游 CDN 区域封锁 |
| python | 下载停滞（60 秒无数据） | `python.org` 同文件实测 ~4.3 KB/s（35 MB 必超停滞阈值） | 直连限速 |
| tomcat | 下载停滞（60 秒无数据） | `dlcdn.apache.org/.../apache-tomcat-11.0.29-windows-x64.zip` 实测 ~330 B/s | 直连限速 |

判断方法：失败详情里的主机全部是**非 GitHub**（或 GitHub 直连），而同轮 GitHub 托管的包（apache、bun、caddy、nginx、minio 等）经 `ghfast.top` 均通过——说明是网络可达性问题而非 binLayout/启动链缺陷。

> 注：`apache` 耗时 343 s 是 13 MB 包在 ~40 KB/s 下的下载时间；与之对照 `nginx` 2 MB/7.9 s、`bun` 已预取/命中缓存 0.3 s。

## 4. 对历史缺陷的复测结论

| 历史报告（12-05/12-06） | 本次结果 | 说明 |
|---|---|---|
| `apache` / `nginx` StartFailed | **PASS** | `5d9243e` 启动链修复生效 |
| `ruby` 加密包被拒 | **PASS**（工具型，仅安装+解压） | 设计内路径，确认不是崩溃 |
| `bun` / `zincsearch` / `memcached` 可执行文件不存在 | **PASS** | binLayout 改为包内真实布局后生效 |
| `golang` 可执行文件不存在 | 未能复测（InstallFailed=网络） | 12-06 02:33 的 JSONL 中曾 Passed；本次卡在下载前 |
| `cliproxyapi` | SkippedManual | 外部依赖型，按设计不启动 |
| `neo4j` StartFailed | 未能复测（InstallFailed=403） | 档案修复仍在，但本网络拿不到包 |
| `elasticsearch` ProbeFailed（观察窗超时） | **待本日大批复测** | 643 MB，见 §6 |

## 5. 遍历暴露的已知缺口（后续修复状态）

1. **镜像只覆盖 GitHub 原始地址**。`gradle` 这类“官方地址 307 跳到 GitHub”的包（以及 `go.dev`→`dl.google.com` 等）会绕过镜像。**2026-12-14 已实现**：直连全部失败且配置了镜像时，`DownloadService` 逐跳探测重定向（禁用自动跳转、最多 5 跳、到达 GitHub 即停），对最终 GitHub 地址追加镜像候选重试；只对非 GitHub 原始地址且未显式给 `FailoverUrl` 生效。单测见 `DownloadMirrorTests`（相对 Location 逐跳解析、重定向后走镜像、无重定向不走镜像）。**未做真网复测**（gradle 原始站点本网络仍不可达）。
2. **JSONL 曾带 UTF-8 BOM**（`File.WriteAllText(..., Encoding.UTF8)`），朴素解析器（`json.loads`）会报 `Unexpected UTF-8 BOM`。已在 `SweepCommands.WriteJsonl` 改为无 BOM 的 `UTF8Encoding(false)`，并已重建后用 `mkcert` 单模块遍历验证 `bom=False`；本目录的数据是拷贝时去 BOM 的等价产物。
3. 控制台日志为 GBK（Windows 重定向），查看需 `iconv -f GBK -t UTF-8`；JSONL 本身是 UTF-8，内容无乱码。
4. **`--only-large` 会静默排除体积未知（`?`）的模块**：`temporal` 就因此跑出"1 个目标 → 0 批"，退出码 0。**2026-12-14 已修**：`SweepPlanner` 在 `--only-large` 下把 `Bytes == null` 的目标按保守策略纳入串行批次（普通遍历仍按小包并发），计划输出同步显示“大(串行)”；单测见 `SweepPlannerTests.Plan_OnlyLarge_IncludesUnknownSizeSerially`。

## 6. 大体积补测

### elasticsearch 9.5.7（643 MB，12-06 ProbeFailed 的修复复测）

- 命令：`flyenv store sweep elasticsearch --only-large --small 1 --disk-mb 6000 --json C:/flyenvsweep/sweep-large-elastic-2026-12-07.jsonl`（20:43 启动）
- 结果：**InstallFailed（670985 ms）**，`Unable to read data from the transport connection: 远程主机强迫关闭了一个现有的连接`。`bytes=674610902`。
- 探测：`artifacts.elastic.co` 支持 Range（206），实测 ~95 KB/s（另一时刻 ~30 KB/s）；按此速率 643 MB 需 2–6 小时。本次在第 11 分钟被服务端断连，且该次失败无备用候选，`.part` 被清理（不带镜像的下载在传输异常时不留断点）。
- 结论：**上游 CDN 断连/限速，包未拿到，`startupGraceSeconds` 修复无法在本网络复测**。机器可读结果：`sweep-large-elasticsearch.jsonl`。

### temporal 1.32.2（90 MB，12-06 StartFailed 复测）

- 包地址为 GitHub Releases（`github.com/temporalio/temporal/...`），走 `ghfast.top` 镜像，约 3 分钟下完。
- 命令：`flyenv store sweep temporal --small 1 --disk-mb 4000 --json ...`（`--only-large` 会因体积探测结果为 `?` 而排除该模块，见 §5 缺口说明）。
- 结果：**PASS（186694 ms）**——生成 `config/temporal-server.yaml` → `temporal-server.exe` 启动 → 端口 7233/7243 探活 → 优雅停止，全链路通过。**12-06 的 StartFailed（binLayout）已修复并复测确认。**
- 机器可读结果：`sweep-temporal.jsonl`。
