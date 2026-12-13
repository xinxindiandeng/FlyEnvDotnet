using System.Text.Json.Serialization;

namespace FlyEnv.Core.PlatformProfiles;

/// <summary>
/// 官方模块平台档案（P2 M1.0 第二步 / 架构 §18.2）。
/// 每模块一份 PlatformProfile.json：全平台必填（win/linux/macos 节），
/// 声明包来源（package.app + libcVariants）、bin 定位（binLayout）、
/// 启停模板（startTemplate/stopMode）、探活与特权；顶层声明版本探测（versionProbe）。
/// 全模型为不可变记录，经 System.Text.Json 源生成上下文序列化（AOT 安全）。
/// </summary>
public sealed record PlatformProfile
{
    /// <summary>模块元数据（flag 名 / 分类 / 展示名）。</summary>
    public ModuleProfile Module { get; init; } = new();

    /// <summary>版本探测（命令 + 参数 + 正则，走 ICommandExecutor）。</summary>
    public VersionProbeConfig VersionProbe { get; init; } = new();

    /// <summary>平台节字典（键：win/linux/macos；大小写不敏感）。</summary>
    public Dictionary<string, PlatformSection> Platforms { get; init; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>模块元数据（P2 M1）。</summary>
public sealed record ModuleProfile
{
    /// <summary>模块规范名（须与 [ServiceModule] flag / ModuleFlags 常量一致，契约测试强校验）。</summary>
    public string App { get; init; } = string.Empty;

    /// <summary>模块分类名（ModuleCategory 枚举名，如 "WebServer"）。</summary>
    public string Category { get; init; } = string.Empty;

    /// <summary>UI 展示名（i18n key 后续 P7 接入；当前为 zh-CN 默认）。</summary>
    public string DisplayName { get; init; } = string.Empty;
}

/// <summary>版本探测配置（命令 + 正则；输出合并 stdout+stderr 后匹配）。</summary>
public sealed record VersionProbeConfig
{
    /// <summary>探测命令（如 "nginx" / "dotnet"）。</summary>
    public string Command { get; init; } = string.Empty;

    /// <summary>命令参数（如 ["-v"]；禁 shell 拼接，走 ArgumentList）。</summary>
    public IReadOnlyList<string> Arguments { get; init; } = Array.Empty<string>();

    /// <summary>版本正则（须含一个捕获组；如 "nginx/(\d+\.\d+\.\d+)"）。</summary>
    public string Regex { get; init; } = string.Empty;
}

/// <summary>单平台节（win/linux/macos 各一份，契约测试强校验必填）。</summary>
public sealed record PlatformSection
{
    /// <summary>包来源（下载源 app 名与 libc 变体）。</summary>
    public PackageRef Package { get; init; } = new();

    /// <summary>bin 相对布局（相对安装根，如 ["bin/nginx"]；禁硬编码绝对目录）。</summary>
    public IReadOnlyList<string> BinLayout { get; init; } = Array.Empty<string>();

    /// <summary>启停模板（P3 生效；占位声明）。</summary>
    public string StartTemplate { get; init; } = string.Empty;

    /// <summary>
    /// 实际启动的可执行文件（可空；null=用 binLayout 解析结果）。
    ///
    /// 存在理由：PostgreSQL 的 binLayout 是 <c>pg_ctl</c>（版本探测/停止都用它），
    /// 但 <c>pg_ctl start</c> 是 daemon 化启动——父进程拉起 postgres 后立刻退出，
    /// 生命周期会判成"启动即退"。真正该常驻的是同目录的 <c>postgres</c>。
    /// 只有"锚点可执行文件"和"常驻进程"不是同一个时，这里才需要覆盖。
    /// </summary>
    public string? StartCommand { get; init; }

    /// <summary>
    /// 是否跳过商店全量遍历的"启动冒烟"（默认 false=参与）。
    ///
    /// 少数服务无法在无人值守环境启动：RoadRunner 需要用户项目的 .rr.yaml，
    /// Tomcat 依赖宿主机 Java，Numa 需要用户配置。
    /// 把它们的启动写成假参数只会制造假失败；遍历应明确记为"仅验证安装"。
    /// 注：RabbitMQ 依赖的 Erlang 已由 Requires 注入（不需要宿主机预装），
    /// 但它首次启动要建 mnesia 库，遍历的观察窗口仍不够稳，故保留跳过。
    /// </summary>
    /// <remarks>
    /// 用"跳过"而不是"参与"命名：源生成的 JSON 反序列化对缺失的 bool 属性
    /// 不保留属性初始化器（实测为 false），若属性叫 SmokeStart 并默认 true，
    /// 所有未写该字段的档案都会被误判成"跳过启动"。SkipSmokeStart 的零值与
    /// 期望语义一致，缺字段即参与。
    /// </remarks>
    public bool SkipSmokeStart { get; init; }

    /// <summary>
    /// 启动参数（可空；与 BinLayout[0] 配套）。支持 {root} 占位符渲染为安装根。
    ///
    /// 存在理由（2026-12-03 对齐上游 FlyEnv 时确认）：不少服务「光有可执行文件跑不起来」——
    /// PHP 的 php.exe 只会打印用法（要 php-cgi.exe -b 127.0.0.1:9000 才是 FastCGI 服务），
    /// MySQL 的 mysqld.exe 必须带 --defaults-file 与 --datadir 且首次要 --initialize-insecure。
    /// 这些是**数据**而不是行为，所以放进档案而不是给每个模块写 if 分支；
    /// 参数顺序有意义（mysqld 要求 --defaults-file 必须排第一），因此按数组原序拼装。
    /// </summary>
    public IReadOnlyList<string>? StartArguments { get; init; }

    /// <summary>停止模式（如 "graceful"/"kill"）。</summary>
    public string StopMode { get; init; } = string.Empty;

    /// <summary>
    /// 启动就绪的额外宽限秒数（可空/0=只等遍历的观察窗口）。
    ///
    /// 少数服务冷启动天然慢：Elasticsearch 是 JVM + 依赖注入，本机实测约 40 秒才 bind 9200，
    /// 遍历默认 6 秒观察窗会把「慢」判成「缺陷」（实测失败过一轮）。这是**数据**，
    /// 所以放档案：遍历据此把端口探活轮询的上界放宽到 max(观察窗口, 本值)，
    /// 先就绪就先通过，不会把每个服务都拖满整个宽限期。
    /// </summary>
    public int? StartupGraceSeconds { get; init; }

    /// <summary>
    /// 精确停止命令（可空；P3 M1 第二步）。
    /// graceful 模式下优先执行此命令（如 nginx -s quit）；支持 {root} 占位符。
    /// 未声明时回退 KillTree（按 PID 树杀）。
    /// </summary>
    public string? StopCommand { get; init; }

    /// <summary>停止命令参数（如 ["-s","quit"]；与 StopCommand 配套，可空）。</summary>
    public IReadOnlyList<string>? StopArguments { get; init; }

    /// <summary>声明的监听端口（P4 结转 A11 端口登记；可空，如 [80,443]，启动后登记运行态）。</summary>
    public IReadOnlyList<int>? Ports { get; init; }

    /// <summary>
    /// 依赖模块（如 RabbitMQ 依赖 erlang；可空）。启动时把依赖模块的环境注入
    /// （PATH 段 + 私有变量）一并渲染进子进程环境。
    ///
    /// 为什么需要：RabbitMQ 自己的安装根里没有 erl.exe，rabbitmq-server.bat 靠
    /// ERLANG_HOME / PATH 里的 erl 找运行时。没有这段注入就只能要求用户自己装 Erlang
    /// 并配好环境变量——而 Erlang 明明是本产品自己安装的模块（实测 2026-12-12）。
    /// 依赖未安装时不阻断启动：让子进程自己报错，措辞比我们猜的准。
    /// </summary>
    public IReadOnlyList<string>? Requires { get; init; }

    /// <summary>探活命令（P4 监控使用；可空）。</summary>
    public string? HealthProbe { get; init; }

    /// <summary>特权声明（如 "admin"；P3 权限评估使用；可空）。</summary>
    public string? Privileges { get; init; }
}

/// <summary>包来源声明。</summary>
public sealed record PackageRef
{
    /// <summary>下载源中的 app 名（可与 flag 不同，如 flag=mysql 源内为 "mysql"）。</summary>
    public string App { get; init; } = string.Empty;

    /// <summary>libc 变体（如 ["glibc"]/["musl"]/[] 任意）；linux 节用于 Alpine 选择或明确报错（I3）。</summary>
    public IReadOnlyList<string> LibcVariants { get; init; } = Array.Empty<string>();
}
