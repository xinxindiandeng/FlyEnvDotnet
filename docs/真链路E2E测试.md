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

## 2. 四条链路与各自的判据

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

## 3. 门控：默认不跑

`[E2eFact]` 在 `FLYENV_E2E != 1` 时把用例标成 **Skip**。所以：

```bash
# 本地/普通门禁：14 条全部 Skip，13ms，不下载任何东西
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
- 上传 `e2e.log`、trx、以及**证据目录**：用例删除运行目录前会把站点 conf 与站点日志拷出来。

## 5. 已知约束（如实记录）

| 约束 | 原因 | 后果 |
| :--- | :--- | :--- |
| 只在 Windows 跑 | 被测包是 Windows 版（`mysqld.exe` / `nginx.exe`） | 跨平台差异不在本层覆盖范围 |
| 运行目录必须是纯 ASCII 路径 | MySQL 官方包在非 ASCII 路径下会截断自身路径（basedir 落到盘根） | 用例在造目录时就检查并给出明确错误，而不是让 mysqld 报一句看不懂的话 |
| 固定占用 3306 与 9000 | 产品契约：phpMyAdmin 的 config 写 3306，nginx 的 `fastcgi_pass` 写 9000 | 机器上已有 MySQL/PHP-FPM 时本层会失败——所以它默认不跑 |
| 版本从源里取最新，不硬编码 | 硬编码版本会随源下架而失效，那种红与产品无关 | 副作用：新版本坏了会红（这是想要的信号） |
| 断言只认 ASCII 片段 | CI 控制台编码可能是 GBK，中文输出会乱码 | 失败消息里的中文可能显示为乱码，但版本号/端口/状态码/行数据可读 |

## 6. 与"单元测试完善"的关系

本层不替代单元测试，而是补上"单元测试结构上无法覆盖"的那一段：
单测能证明 `NginxConfRenderer` 输出里有 `access_log` 这一行，
但只有本层能证明**nginx 认这一行、并且真的把请求写进那个文件**。
两者缺一：只有单测 → 渲染器自说自话；只有 E2E → 失败时定位不到是哪一行逻辑。
