# 真链路 E2E 测试（tests/FlyEnv.E2E.Tests）

> 一句话：**不验证"返回成功"，只验证"用户能看到的业务效果"**——
> nginx 真的把那份 HTML 发出来了、PHP 真的把 20+22 算成了 42、
> MySQL 里的行真的增删改查了、phpMyAdmin 真的能登录并改到库。

## 1. 为什么要这一层

已有的三层测试各有一个"盲区"，它们都不是缺陷，而是分工使然：

| 层 | 用什么 | 证明了什么 | **证明不了什么** |
| :--- | :--- | :--- | :--- |
| 单元测试（Core/Infra/App/Ui） | 桩、假实现 | 逻辑分支正确 | 真实 nginx/mysql 能不能跑 |
| `FlyEnv.FlowTests` | 真组件 + **替身**网络对端（MiniHttpServer）+ 心跳夹具 | 编排、隔离、收尸逻辑正确 | 渲染出的 conf 在真 nginx 上是否合法、fastcgi 端口对不对 |
| `store-sweep` | 真实包 | 装得上、起得来、端口在听、停得掉 | 起来了**是否真的在干活**（端口在听 ≠ 正确响应） |
| **本层（e2e）** | 真实包 + 真实协议 | HTTP 正文、响应头、SQL 行数据、重启后持久性 | 跨平台差异（只在 Windows runner 跑） |

端口在听是一个很弱的信号：`root` 指错、`location` 顺序反了、`fastcgi_pass` 写错端口，
这三种情况端口都照样在听。只有把请求发出去、把正文读回来才能发现。

## 2. 按类别覆盖与各自的判据

### 2.1 Web 服务器（`WebServerE2eTests`）

| 断言 | 为什么这条断言不可省 |
| :--- | :--- |
| `GET /` → 200 且正文含随机 token | token 是写进 `index.html` 的随机串：正文里有它，才证明响应来自**这个根目录**，而不是 nginx 默认页或上一个站点残留 |
| `GET /.env`、`GET /.git/config` → 404 | 这两个文件**确实存在**（用例主动创建）。文件不存在时的 404 是 nginx 默认行为，测不出 location 规则有没有写进 conf |
| `GET /style.css` → `Cache-Control: max-age=43200` | 断言响应头而不是状态码：`expires 12h` 丢失时状态码仍是 200 |
| `vhost/logs/{域名}.log` 含 `GET /` | 站点日志是新能力，只有"请求真的被记到这个文件里"才算落地 |
| 改端口 → 新端口 200 且 conf 里 `listen` 已改 | **"命令返回 0"不等于"配置生效"**（FLY1605 的原始教训）。同端口在听时无法用探针判断，所以这里改的是一个真会变的观测量 |
| 删站点 → conf 消失、站点目录保留 | 删配置不能删用户文件；conf 残留会让 nginx 重启后加载幽灵站点 |

### 2.2 PHP（`PhpE2eTests`）

- 页面写的是 `<?php echo 'php-exec-' . (20 + 22); ?>`，断言正文含 `php-exec-42` 且**不含** `<?php`。
- 用 `20+22` 而不是字面 `42`：只有被解释器算过才会得到 42；源码被当静态文件发送时页面上出现的是 `20+22`。
- 另外断言 `PHP_VERSION` 与**安装的版本**主版本一致——防止"站点配了 8.4，实际连的是别处的 9000 端口上的旧 PHP"。
- 顺序要求：先起 PHP 并等到 9000 可连接，再起 nginx。否则只能看到 502，失败原因会被误读。

### 2.3 MySQL（`MySqlE2eTests`）

| 步骤 | 断言 |
| :--- | :--- |
| 建库建表 | `SHOW TABLES` 里真的出现表名（不只看 exit code） |
| 插入两行 | `SELECT COUNT(*), SUM(qty)` → `2\t3` |
| 更新 | `qty + 40` 后读回 `41` |
| 删除 | 剩余 `1` 行，被删的那行 `COUNT(*)` = `0` |
| 删库 | `SHOW DATABASES LIKE ...` 为空 |
| 重启后 | 标记行仍在 → 数据落在 datadir，而不是临时表/内存 |

用的是**产品自己解压出来的 `mysql.exe`**，不是第三方驱动：客户端也在被测范围内。
密码固定 `root/root` —— 这不是巧合，而是 `MysqlConfigBootstrapper.DefaultRootPassword`
与 my.ini 里的 init-file 构成的契约（每次启动复位）。

### 2.4 phpMyAdmin（`PhpMyAdminE2eTests`）

这条最容易"看着绿其实是假的"：phpMyAdmin 的错误页**也返回 200**。所以判据分三层：

1. **初始化**：建站后 `config.inc.php` 存在，含 `127.0.0.1`、`3306`、`blowfish_secret`；
   登录页能渲染出 `pma_password` 输入框与 CSRF token。
2. **能否访问 MySQL**：POST `root/root` 登录 → 拿到 `phpMyAdmin` 会话 cookie、页面上不再出现密码框；
   登录后的首页里能看到产品预置的库名 `pma_e2e`。
3. **能否操作 MySQL**：通过 phpMyAdmin 提交 `INSERT/UPDATE/DELETE`，
   然后**用 `mysql.exe` 直连核对行数据**。
   —— 效果由数据库本身证明，而不是由 phpMyAdmin 的页面证明。

### 2.5 服务全生命周期（`ServiceLifecycleE2eTests`）

前面四节都是"装配好之后测行为"，唯独**卸载**这条路径在 CI 里从来没被真实走过。
而它恰好是最容易做成"显示效果"的地方：旧版 `pkg remove` 只删索引条目，解压目录原样留在磁盘上
（文案自己都写着"磁盘文件需手动清理"），模块页仍判"已安装"，用户删了又"回来"了。

| 步骤 | 断言（外部可观测事实，不看退出码） |
| :--- | :--- |
| 装 | `modules/nginx` 存在，且能按名字找到 `nginx.exe`（索引写"已安装"不算证据） |
| 起 | 输出里的 `pid=` 解析出的进程**真的活着**（不是"打印了 pid 就退出"） |
| 服务 | `GET /` → 200 且正文含随机 token（"端口在听"升级为"服务的是这个目录"） |
| 停 | 端口在 60s 内**不再接受连接** |
| 卸 | `modules/nginx` 目录消失；`pkg list` 里没有这个版本 |
| 再起 | 退出码非 0、消息点名该版本、且**3 秒窗口内端口始终不开放**（失败必须是"没起来"） |

两处刻意的设计：

- **"没起来"必须有观察窗口**：立刻探测会通过，因为在进程来得及 bind 之前就断言了——
  那等于什么都没验。所以是"3 秒内持续确认不开放"，而不是"探一次不通就过"。
- **卸载前判运行态**：Windows 上删运行中的 exe 会被文件锁挡下（报 `deleteFailed`，
  看着像"文件被占用"这种玄学原因），Linux 上 `unlink` 反而会成功，留下
  "文件已删、进程还在跑"的假状态。所以 `pkg remove` 先查运行态并给出可执行的下一步
  （`flyenv service stop <module>`），而不是靠文件系统兜底。

### 2.6 服务类别全覆盖（14 类）

`ModuleCategory` 的每个**有常驻服务**的分类至少有一个场景（`Console` / `AiCoding` 是纯 CLI
工具型，没有常驻进程，"服务是否正常"不适用）。每类的判据都落在**该服务自己的协议**上，
而不是"端口在听"或"命令返回 0"。

这张表不是文档结论，而是可执行的断言：`CoverageAuditTests` 从模块档案
（`src/FlyEnv.Modules/*/PlatformProfile.json`）读出产品实际有哪些分类，再与本工程的源码交叉校验，
少一类就红（见 2.8）。

| 类别 | 模块 | 判据（外部可观测事实） | 状态 |
| :--- | :--- | :--- | :--- |
| Web 服务器 | nginx | 见 2.1 | ✅ |
| Web 服务器 | caddy | 正文来自我们写的 Caddyfile + `Server: Caddy`；admin API 的运行态里含我们给的端口 | ✅ |
| 语言与运行时 | php | 见 2.2 | ✅ |
| 语言与运行时 | node | `node -e "console.log(6*7)"` → `42`；再用它起 HTTP 服务取回正文 | ✅ |
| 语言与运行时 | java | `java Main.java`（单文件源码启动 = 编译 + 运行）→ `42`；再用 `com.sun.net.httpserver` 起服务取回正文 | ✅ |
| 语言与运行时 | golang | `go run main.go` → `42`；再用 `net/http` 起服务取回正文 | ✅ |
| 数据库 | mysql | 见 2.3 | ✅ |
| 数据库 | qdrant | 建集合 → 写点 → 按向量检索命中且 payload 逐字一致 → 不存在的集合 404 | ✅ |
| 数据库 | postgresql | 管理员账户下**必须如实失败**：非 0 退出码 + 指出「不能以管理员身份运行」+ 不占用 5432（平台受限，见下） | ⚠ 受限 |
| 数据库 | phpMyAdmin | 见 2.4 | ✅ |
| 缓存与消息队列 | redis | `PING`→`PONG`；`SET/GET` 往返；`INCR` 两次得 1、2（证明状态在服务端累积）；重启后键仍在 | ✅ |
| 服务治理 | consul | `/v1/status/leader` 非空；KV `PUT` 后 `GET`，base64 解码**逐字相等** | ✅ |
| 邮件服务器 | mailpit | SMTP 投递到 `250`，且 `/api/v1/messages` 能按主题查到、按 ID 取回正文 | ✅ |
| 搜索引擎 | meilisearch | 建索引 → 写入文档 → 任务 `succeeded` → 按 token 命中；不存在的词必须 0 命中 | ✅ |
| 对象存储 | minio | SigV4 签名后建桶 → 写对象 → **读回的字节与写入逐字相同** → 删除后 404 + `NoSuchKey` → 重启后仍在；未签名请求必须 403 + S3 XML `AccessDenied` | ✅ |
| 其他 | tomcat | 写进 `webapps/ROOT/index.html` 的 token 能从 8080 取回；404 页面由 Tomcat 自己生成 | ✅ |
| AI | ollama | `/api/version` 的版本与安装版本同源；`/api/tags` 是合法结构；不存在的模型必须 404 并点名 | ✅ |
| 网络隧道 | frps / frpc / cloudflared | 上游无 Windows 构建 → 断言"诚实性"（见下） | ⚠ 降级 |
| FTP | pureftpd / ftpsrv | 同上 | ⚠ 降级 |
| DNS | adguardhome | 同上（numa 在源里**有** 23 个 Windows 版本，但档案声明 `skipSmokeStart`，裸启动需要先有配置，无法无人值守起服务） | ⚠ 降级 |
| 容器运行时 | docker / podman | 同上 | ⚠ 降级 |
| 语言与运行时 | dotnet | 上游无 Windows 构建 → 断言"诚实性"（见下；OneEnv 源 `app=dotnet` 没有 Windows 包，原版是从微软 `releases-index.json` 抓的） | ⚠ 降级 |
| 语言与运行时 | python | 上游**有** 116 个 Windows 版本，但每个都是 `.exe` 安装器：装完之后声明入口 `python.exe` **不存在**，启动必须如实失败且不留进程（见下） | ⚠ 包格式 |

**关于 java 的"版本选择"**：源里只有三个版本——`25` / `8.0.432` / `1`，其中 `25` 是 JDK 25。
`FlyEnvCli.PickLatest` 原先用 `Version.TryParse` 比大小，而它**要求至少两段**（`major.minor`），
`"25"` 被判成解析失败直接过滤掉，于是"取最新"实际装到了 **JDK 8**；而 `java Main.java`
（单文件源码启动）是 Java 11+ 的特性，两条用例当场红在一句与版本无关的「找不到主类」上。
现在改成按**数字段**逐段比较（`25` → `[25]`、`8.0.432` → `[8,0,432]`，缺的段补 0），
并把这组输入钉进 `PickLatestTests`——它是所有真链路场景的版本入口，选错了红的是下游。

**关于 postgresql 的"受限"**：它**有** Windows 构建（6 个版本），装得上，但 PG 明确拒绝以管理员
身份运行（`Execution of PostgreSQL by a user with administrative permissions is not permitted`），
而 GitHub Actions 的 `windows-latest` runner 就是管理员账户。所以这条验的不是"能增删改查"，
而是产品在这条路上有没有做对：安装成功、启动**如实失败**、失败信息**指出原因**（只说"启动失败"
等于把用户留在原地）、失败时不偷偷占着 5432。一旦运行账户不再提权，这条会立刻红——那是该换成
真实全链路（建库 → 建表 → 增删改查 → 重启后仍在）的信号。

**关于四处"降级"**：`pkg fetch frps` / `pureftpd` / `adguardhome` / `docker` 在 Windows 上
返回 **0 个版本**——one-env 源里没有这些构建。缺的是**包源数据**，不是产品代码，所以不编造"装成功"。
`UnavailableUpstreamE2eTests` 断言的是产品的诚实性：

1. 查询如实返回"没有任何可下载项"（输出里一个 `https://` 都没有）；
2. 安装失败必须返回**非 0 退出码**（返回 0 会让"装了个不存在的东西"看起来成功）；
3. 启动失败必须点名模块与版本，且输出里**不含 `pid=`**（不能偷偷拉起进程）。

这三条同时也是回归护栏：一旦上游收录构建，第 1 条会立刻红，提示把真实全链路补上。

**关于 python 的"包格式"**：它跟上面四处**不是同一种病**，不能混在 `AssertNoBuildAsync` 里。
`pkg fetch python` 返回 **116 个版本**、每个都带下载地址，所以「输出里没有任何 URL」这条判据对它
直接是假的——实测就是这条断言把 e2e 弄红过一次。真实的缺陷链是：

```
上游只发 python-3.15.3-amd64.exe（.exe 安装器，MZ 头）
  → SafeArchiveExtractor 按魔数分派：MZ 归入「单文件可执行包」
  → 安装器被原样拷进 modules/python/3.15.3/，没有被解包成运行时
  → 档案声明的 binLayout（{root}/python.exe）不存在
  → 启动必然失败
```

所以 `PythonInstallerOnlyE2eTests` 断言的是这条链上的两个外部事实：
① **上游形态**——每个下载项都以 `.exe` 结尾（上游改发 zip/tar.gz 时立刻红，那是该换真实全链路的信号）；
② **产品后果**——装完之后 `python.exe` **不存在**、启动非 0、点名模块、输出不含 `pid=`。

先判 `pkg install` 成功再断言 ②，是为了不让它白捡绿：没有安装目录时"目录里没有 python.exe"恒真，
产品彻底坏掉也照样通过，等于没测。

### 2.7 共享装配（`ServiceSceneFixture`）

十几个场景的"建目录 → fetch → install → start → 等就绪 → stop → 收尾"完全相同，
抽在 `ServiceSceneFixture` 里；子类只声明模块名、场景名，以及 `WaitReadyAsync`（本服务的就绪判据）。

生命周期用 `IClassFixture<T>`：**一个场景只装一次、起一次**，多条断言共享同一个实例。
反例是 `PhpMyAdminE2eTests`——它自己实现 `IAsyncLifetime`，于是 4 条用例各装一次
（实测相邻用例间隔 25–30 秒，那是重装 4 个模块 + 一次 mysql `--initialize` 的代价）。
`WebServerLifecycleE2eTests` 则**故意**保持每条用例独立：它的两条用例互相破坏
（一条改端口、一条删站点），共享会让第二条去操作第一条改过的 conf，那才是真正的假绿。

### 2.8 审计本身也要有判据

覆盖表最容易的退化不是"红"，而是**悄悄少一条**：删掉一个场景文件，`dotnet test` 依然全绿，
只是少覆盖一个分类。所以覆盖这件事本身被写成了断言（`CoverageAuditTests`，普通 `[Fact]`，
毫秒级、不下载、`ci.yml` 每次 PR 都跑）：

| 断言 | 防的是什么 |
| :--- | :--- |
| 档案里每个有常驻服务的分类 ⊆ 覆盖表 | 新增一个分类的模块却没配 E2E 时，合并前就红 |
| 覆盖表里的模块必须在测试源码里出现 | 表还在、场景被删了的"空头支票" |
| 真实场景不得出现在 `AssertNoBuildAsync` 列表里 | 把真实全链路偷偷降级成"诚实判据" |
| 平台受限（有构建但跑不了）不得声明成"无构建" | 上游补包时没有任何信号提醒换成真链路 |
| 表里的分类必须与模块档案一致 | 分类记错——它不会让任何用例变红，只会让审计报告说谎 |

自证会红：删掉表里的 minio 一行 → `EveryServiceCategory_HasEndToEndCoverage` 红并点名
`ObjectStorage`；把 minio 降级成 `HonestCriterion` → `DeclaredScenes_ExistInTestSources` 红。
两次注入各只让对应的那一条变红，其余不受影响。

**签名算法单独自证**（`S3SignatureTests`）：S3 的写操作必须签名，而签名错误与服务故障都表现成
`403`。所以 SigV4 先用 AWS 文档公布的两条样例（GET Object / PUT Object）逐位比对，
再拿去打 minio——这样出现的 403 只可能是服务侧问题，不会把"我算错了"误读成"产品坏了"。

## 3. 门控：默认不跑

`[E2eFact]` 在 `FLYENV_E2E != 1` 时把用例标成 **Skip**。所以：

```bash
# 本地/普通门禁：48 条真链路全部 Skip，1 秒内完成，不下载任何东西
dotnet test tests/FlyEnv.E2E.Tests

# 真跑（会下载 ollama ~1.6GB、mysql ~250MB、meilisearch ~340MB，以及 php/nginx/redis/…）
FLYENV_E2E=1 dotnet test tests/FlyEnv.E2E.Tests -c Release
```

⚠ 报错数对不上是正常的：`FLYENV_E2E=1` 那一轮 trx 里是 **69 条**
= 48 条真链路 + 5 条 `CliResultTests` 的整形单测（`CliResult.Squeeze` 是失败诊断的整形层，
它自己出错的表现是"门禁红了但没人知道为什么"，所以它必须跟着一起跑）
+ 3 条 `S3SignatureTests`（SigV4 与 AWS 公开样例比对）
+ 3 条 `CoverageAuditTests`（覆盖审计）
+ 10 条 `PickLatestTests`（版本选择：**选错版本，红的是下游那句不相干的报错**）。

为什么用 Skip 而不是"不写这些测试"：跳过会出现在报告里（Skipped 计数），
"这组链路存在但从没跑过"是一件可查的事实；藏进注释里则根本没人会知道它需要验证。

## 4. CI

`.github/workflows/e2e.yml`（windows-latest）：

- 触发：push 到 `ci/main/master` 且命中 `src/**` 或本用例目录；每周一 03:00 CST 定时；可手动。
- 构建：显式构建 CLI（本测试**不引用** CLI，黑盒），并把 `FLYENV_CLI_PATH` 指过去。
- 失败时把每条用例的断言消息写进 check-run annotation（job 日志要登录才能下载，注解匿名可读）。
- 上传 `e2e.log`、trx、**证据目录**（站点 conf、站点日志、模块自己的 `logs/*.log`）、
  以及 `RUNNER_TEMP` 里的 `e2e-progress.log`（每条 CLI 命令一行）。

首次全绿：run [48114952703](https://github.com/xinxindiandeng/FlyEnvDotnet/actions/runs/48114952703)
（`b08b031`）—— 14/14 通过，测试本身 2.9 分钟，整条流水线约 5 分钟。

### 4.1 跑测试这一步不能用管道（实测踩过）

第一版写成 `dotnet test … | Tee-Object -FilePath e2e.log`，为了"运行中能看到进度"。
结果是**测试早就跑完了，界面永远显示运行中**：

| 时间 | 发生了什么 |
| :--- | :--- |
| 16:20:29 | 这一步开始，`dotnet test` 起来 |
| 16:22:15 | 打印 `Total tests: 14 / Passed: 2 / Failed: 12`，dotnet 退出 |
| 16:43:24 | 人手动取消，这一步才结束（`$LASTEXITCODE` 那行从没执行过） |

原因是 PowerShell 的管道要等**写端全部关闭**（EOF）才收尾，而 dotnet 拉起的常驻子进程
（MSBuild 服务节点、被 CLI 启动的服务）继承了那个写端。**测试进程退出 ≠ 管道 EOF。**

现在改成 `cmd /c "dotnet … > e2e.log 2>&1"`：句柄直接交给子进程写，
父进程只等**进程退出**；进度靠按偏移量轮询 `e2e.log` 回显。
判据仍是 dotnet 的退出码与 trx —— 回显只负责"看得见"，不参与判定。

**推论**：任何"守护型子进程 + 管道"的组合都有这个风险。
产品侧同一类坑已先踩过一次（`SpawnTreeAsync` 必须重定向子进程 stdout，否则
`flyenv service start nginx | grep` 永不返回），这里是它在 CI 脚本里的复现。

### 4.2 计数门禁：「job 成功」必须能说清跑了几条

`job 成功` 本身区分不了「69 条全过」与「0 条被跑」。这不是理论问题：
`f60998c` 那轮 **4m52s 全绿**，但当时没有任何办法证明它跑了几条 ——
job 日志匿名 403、trx 在 artifact 里要登录、注解只有一条 Node 20 警告。
而同一批用例在下一轮就红了一条（MeiliSearch 180s 不监听）。
**一个无法自证的绿，等于把 flaky 藏起来。**

所以这一步末尾有三道门禁：

| 判据 | 红线 |
| :--- | :--- |
| trx 必须存在 | 没有 trx = 进程直接崩了，拒绝判绿 |
| `Counters.total > 0` | total=0 说明测试根本没被发现 |
| `Counters.notExecuted == 0` | 门控已开时不该有跳过；跳过=那条断言这次没验证过 |

计数**从 trx 读，不从日志字符串猜**。日志摘要格式会随 `--logger` 变：
本步用 `--logger console;verbosity=normal`，摘要是三行
（`Test Run Successful.` / `Total tests: 69` / `Passed: 69`），
而默认 logger 才是单行的 `Passed!  - Failed: 0, Passed: 69, …`。
按前缀猜错过了两次（先漏 `Skipped!`，再漏三行格式）——每次都是"门禁自己红了，
但原因与产品无关"，白跑一轮。

计数同时抬成 `::notice` 注解（匿名可读），失败时抬 `::error`。
两者同一个理由：结论得让别人自己看得见，不能只活在被登录墙挡住的 job 日志里。

门禁自证：喂四种假 trx（正常 / 全跳 / total=0 / 无 trx），结论必须是 绿/红/红/红。
不喂过的门禁不能算门禁 —— 它最危险的失败模式是"从来不报错"。


## 5. 失败时必须能回答"为什么"

E2E 的价值不在"红"，而在"红得有原因"。两层保证：

1. **产品侧**：`LifecycleCoordinator` 给 `SpawnTreeAsync` 一个 `BoundedTextTail`，
   秒退时把子进程 stderr 的尾巴写进 `app.service.exitedAfterStart` 的消息。
   - 之前：`nginx 启动后立即退出（进程未保持运行）` —— 失败成立、原因蒸发，只能靠猜。
   - 现在：同一条消息后面跟着 `nginx: [emerg] bind() to [::]:50359 failed`。
   - 子进程一句话都没说时如实写「（子进程没有输出）」，不编造。
2. **测试侧**：`ServiceDiagnostics.ExplainNginxAsync` 在启动失败时追加
   `nginx -t` 的输出与安装目录 `logs/error.log` 的尾巴（`bind` 失败只写在那里）。

另外每个场景开头会记一行环境事实：

```
[env] ipv6-bind=True/False os=… scene=web
```

因为站点 conf 里有 `listen [::]:<port>`，而**禁用 IPv6 的机器上 nginx 会因为 bind 失败
整体退出**——那不是"某个站点不工作"，是这台机器上所有站点都不工作。
把这一条记在进度日志里，红的时候就能一眼分清「产品缺陷」与「这台机器没有 IPv6」。

### 5.1 这一层已经抓到的两个真实缺陷（2026-12-08）

单测结构上抓不到，因为两者都要求「真进程 + 真机器状态」：

| 缺陷 | 现场证据 | 为什么单测抓不到 | 修法 |
| :--- | :--- | :--- | :--- |
| nginx 因包内默认 server 抢 80 而整体起不来 | `[emerg] bind() to 0.0.0.0:80 failed (10013 ... forbidden by its access permissions)`；用户站点在 50359，与 80 无关 | 单测只验证 conf 文本，不会去 bind 端口；而 80 在 CI/dev 上「有没有被 http.sys 保留」取决于机器 | 启动前探测包内默认端口，绑不上就把那个 `server` 块整段注释（可逆、带说明）；能绑就一个字不改 |
| PHP 因 opcache 拿不到共享内存而 Fatal Error 退出 | `Fatal Error Opcode handlers are unusable due to ASLR. Please setup opcache.file_cache ...` | 单测不启动 php-cgi，只看 ini 里有没有 `zend_extension` 那行 | ini 里补 `opcache.file_cache` + `file_cache_fallback=1`（失败时只关 opcache，不打死 PHP） |

这两条都验证了同一件事：**"配置写对了"与"服务活着"是两件事**，
而 E2E 的价值就是把后者钉住。

## 6. 已知约束（如实记录）
| 约束 | 原因 | 后果 |
| :--- | :--- | :--- |
| 只在 Windows 跑 | 被测包是 Windows 版（`mysqld.exe` / `nginx.exe`） | 跨平台差异不在本层覆盖范围 |
| 运行目录必须是纯 ASCII 路径 | MySQL 官方包在非 ASCII 路径下会截断自身路径（basedir 落到盘根） | 用例在造目录时就检查并给出明确错误，而不是让 mysqld 报一句看不懂的话 |
| 固定占用 3306 与 9000 | 产品契约：phpMyAdmin 的 config 写 3306，nginx 的 `fastcgi_pass` 写 9000 | 机器上已有 MySQL/PHP-FPM 时本层会失败——所以它默认不跑 |
| 版本从源里取最新，不硬编码 | 硬编码版本会随源下架而失效，那种红与产品无关 | 副作用：新版本坏了会红（这是想要的信号） |
| 断言只认 ASCII 片段 | CI 控制台编码可能是 GBK，中文输出会乱码 | 失败消息里的中文可能显示为乱码，但版本号/端口/状态码/行数据可读 |
| 需要 IPv6 才能跑 | 站点 conf 目前无条件写 `listen [::]:port` | 无 IPv6 的机器上 nginx 起不来；进度日志里的 `ipv6-bind` 就是为此留的 |
| 网络隧道与 FTP 只有"诚实判据" | one-env 源里这两类没有 Windows 构建（`pkg fetch` 返回 0 个版本） | 真实全链路被上游数据阻塞；用例改为断言"产品如实报告装不上"，并在上游收录后立刻变红提醒 |
| tomcat 依赖 JDK | `catalina.bat` 要求 `JAVA_HOME` / `JRE_HOME`；产品尚未做"Java 模块依赖注入" | 用例从 `PATH` 反推 `JAVA_HOME` 兜底；CI 镜像自带 JDK。产品侧该补的是模块依赖声明 |
| PostgreSQL 在管理员账户下无法启动 | PG 的安全设计：`Execution of PostgreSQL by a user with administrative permissions is not permitted` | GitHub Actions 的 runner 就是管理员，所以这条链路在 CI 上永远跑不了。数据库类别的第二个实现改用 qdrant（向量库），与 mysql 互补。产品侧该补的是"以管理员身份运行时给出本地化的明确提示"，而不是让用户面对一屏英文秒退 |
| 大包会拖长耗时 | ollama ~1.6GB、meilisearch ~340MB、mysql ~250MB | 全量跑约 2.2GB 下载；`e2e.yml` 给了 90 分钟 job / 70 分钟 step 上限 |

## 7. 与"单元测试完善"的关系

本层不替代单元测试，而是补上"单元测试结构上无法覆盖"的那一段：
单测能证明 `NginxConfRenderer` 输出里有 `access_log` 这一行，
但只有本层能证明**nginx 认这一行、并且真的把请求写进那个文件**。
两者缺一：只有单测 → 渲染器自说自话；只有 E2E → 失败时定位不到是哪一行逻辑。
