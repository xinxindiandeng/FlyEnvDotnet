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

## 2. 五条链路与各自的判据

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

## 3. 门控：默认不跑

`[E2eFact]` 在 `FLYENV_E2E != 1` 时把用例标成 **Skip**。所以：

```bash
# 本地/普通门禁：15 条全部 Skip，13ms，不下载任何东西
dotnet test tests/FlyEnv.E2E.Tests

# 真跑（会下载 mysql ~250MB、php、nginx、phpmyadmin，起真实进程）
FLYENV_E2E=1 dotnet test tests/FlyEnv.E2E.Tests -c Release
```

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

## 7. 与"单元测试完善"的关系

本层不替代单元测试，而是补上"单元测试结构上无法覆盖"的那一段：
单测能证明 `NginxConfRenderer` 输出里有 `access_log` 这一行，
但只有本层能证明**nginx 认这一行、并且真的把请求写进那个文件**。
两者缺一：只有单测 → 渲染器自说自话；只有 E2E → 失败时定位不到是哪一行逻辑。
