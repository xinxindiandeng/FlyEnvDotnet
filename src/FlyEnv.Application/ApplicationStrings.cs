using FlyEnv.Core.Localization;

namespace FlyEnv.Application;

/// <summary>
/// 应用层文案字典（i18n 就绪：key → zh-CN 默认值，经 Core StringCatalog）。
/// 静态构造即注册（CLR 保证首次访问成员前执行）；属性访问器供调用点引用（语法与常量一致）。
/// 后续多语言：仅在目录中追加其它 culture 的 Register，调用点与测试零改动。
/// </summary>
internal static class ApplicationStrings
{
    static ApplicationStrings()
    {
        // 快照（A4）
        StringCatalog.Register("app.snapshot.storeMissing", "快照存储不存在：{0}");
        StringCatalog.Register("app.snapshot.casConflict", "快照 CAS 冲突（版本已变更）");
        // 注册表（A6）
        StringCatalog.Register("app.registry.duplicateModule", "重复注册模块：{0}");
        StringCatalog.Register("app.registry.duplicateExtension", "扩展模块重复注册：{0}");
        // 宿主编排（A1）
        StringCatalog.Register("app.orchestration.spawnFailed", "拉起 ModuleHost 失败：{0}");
        // IPC（A2）
        StringCatalog.Register("app.ipc.handshakeClosed", "握手失败：连接关闭");
        StringCatalog.Register("app.ipc.handshakeRejected", "握手被拒绝");
        StringCatalog.Register("app.ipc.versionMismatch", "协议版本不兼容：服务端 {0} / 客户端 {1}");
        StringCatalog.Register("app.ipc.connectFailed", "连接失败：{0}");
        StringCatalog.Register("app.ipc.noSession", "会话不存在：{0}");
        StringCatalog.Register("app.ipc.callTimeout", "调用超时未收到响应");
        StringCatalog.Register("app.ipc.callFailed", "调用失败：{0}");
        // 事件总线（A5，Serilog 模板）
        StringCatalog.Register("app.events.handlerFailed", "事件处理失败: {Type} {Message}");
        // 生命周期仲裁（A3）
        StringCatalog.Register("app.service.busy", "{0} 已有操作进行中，拒绝并发请求");
        StringCatalog.Register("app.service.alreadyRunning", "{0} 已在运行（版本 {1}）");
        StringCatalog.Register("app.service.notRunning", "{0} 未运行");
        StringCatalog.Register("app.service.notInstalled", "{0} 版本 {1} 未安装");
        StringCatalog.Register("app.service.profileMissing", "{0} 缺少平台档案");
        StringCatalog.Register("app.service.startFailed", "{0} 启动失败：{1}");
        // {1}=子进程自己打出来的 stderr 尾巴。没有它，「启动后立即退出」只说明失败，
        // 不说明原因（实测：CI 上 nginx 的 `[emerg] bind() ...` 就这么被丢掉了）。
        StringCatalog.Register("app.service.exitedAfterStart", "{0} 启动后立即退出（进程未保持运行）：{1}");
        // 秒退但子进程一句话都没说：如实说「没输出」，不编造原因。
        StringCatalog.Register("app.service.noChildOutput", "（子进程没有输出）");
        // Linux rootless：特权端口授权缺失时给「可执行的一步」，而不是一句"权限不足"。
        // {0}=模块标识，{1}=端口列表，{2}=建议命令（可能为空）。
        StringCatalog.Register("app.service.privilegedPortNeedsGrant",
            "{0} 需要绑定特权端口 {1}，当前用户没有 CAP_NET_BIND_SERVICE。请执行一次授权后重试：{2}");
        StringCatalog.Register("app.service.stopFailed", "{0} 停止失败：{1}");
        // 可执行文件不存在时把「实际布局」一并给出：只报 Process.Start 的
        // "cannot find the file specified" 无法定位是档案写错还是包内布局不同。
        // {0}=模块标识，{1}=期望路径，{2}=安装目录实际内容。
        // 刻意单行：多行消息在日志/CI 注解里会被拆开，`grep '^FAIL '` 只能抓到第一行，
        // 诊断信息等于白写（第一轮就是这样丢的）。
        StringCatalog.Register("app.service.binMissing",
            "{0} 的可执行文件不存在：{1}；安装目录实际内容：{2}（多为 binLayout 与包内实际布局不一致，请对照实际内容修正 PlatformProfile.json）");
        StringCatalog.Register("app.service.alreadyPaused", "{0} 已处于暂停状态");
        StringCatalog.Register("app.service.notPaused", "{0} 未处于暂停状态");
        StringCatalog.Register("app.service.pauseFailed", "{0} 暂停失败：{1}");
        StringCatalog.Register("app.service.resumeFailed", "{0} 恢复失败：{1}");
        StringCatalog.Register("app.service.prepareFailed", "{0} 启动前置准备失败：{1}");
        StringCatalog.Register("app.service.initializeFailed", "{0} 数据目录初始化失败（退出码 {1}）：{2}");
        // 本地通知（A16 包流程 / 生命周期收尾）
        StringCatalog.Register("app.notify.installDone", "安装完成：{0} {1} 已解压到 {2}");
        StringCatalog.Register("app.notify.installFailed", "安装失败：{0} {1} — {2}");
        StringCatalog.Register("app.notify.servicePaused", "已暂停 {0}（进程 {1} 仍在，端口未释放；恢复后继续）");
        StringCatalog.Register("app.notify.serviceResumed", "已恢复 {0}（进程 {1}）");
        // 通知标题（横幅主句；正文可含诊断细节，标题必须是用户母语）。
        StringCatalog.Register("app.notify.title.installDone", "安装完成");
        StringCatalog.Register("app.notify.title.installFailed", "安装失败");
        StringCatalog.Register("app.notify.title.servicePaused", "服务已暂停");
        StringCatalog.Register("app.notify.title.serviceResumed", "服务已恢复");
        // AI 内置提示词模板名（AI 页下拉可见）。
        StringCatalog.Register("app.ai.prompt.diagnose", "环境诊断");
        StringCatalog.Register("app.ai.prompt.config", "配置生成");
        StringCatalog.Register("app.ai.prompt.explain", "命令解释");
        // 站点（A15）
        StringCatalog.Register("app.site.invalidName", "站点域名无效：{0}");
        StringCatalog.Register("app.site.invalidPort", "站点域名里的端口无效（应为 1–65535）：{0}");
        StringCatalog.Register("app.site.exists",
            "站点 {0} 已存在：改字段请用「编辑」（命令行 `site update {0} ...`），新建请换一个域名");
        StringCatalog.Register("app.site.rootMissing", "站点根目录不存在：{0}");
        StringCatalog.Register("app.site.notFound", "站点不存在：{0}");
        StringCatalog.Register("app.site.hostsDenied", "无法写入 hosts（需要管理员权限）：{0}。可加 --skip-hosts 跳过，自行把域名指向 127.0.0.1");
        StringCatalog.Register("app.site.confTestFailed", "{0} conf 校验失败：{1}");
        // phpMyAdmin 建站计划（上游是 MySQL 工具栏「一键建站」，本项目落成显式一步）
        StringCatalog.Register("app.pma.phpRequired", "请先选择 PHP 版本（phpMyAdmin 是 PHP 程序，必须有 php-cgi 才能跑）");
        StringCatalog.Register("app.pma.notInstalled", "phpMyAdmin 尚未安装：请先在包管理里安装一个版本再建站");
        // 隧道（A15 / P4 结转）
        StringCatalog.Register("app.tunnel.disabled", "站点 {0} 未启用隧道（--tunnel 创建，或改 sites.json）");
        StringCatalog.Register("app.tunnel.alreadyRunning", "站点 {0} 隧道已在运行");
        StringCatalog.Register("app.tunnel.startFailed", "隧道启动失败（cloudflared 未安装或不可执行？）：{0} {1}");
        StringCatalog.Register("app.tunnel.notRunning", "站点 {0} 隧道未运行");
        StringCatalog.Register("app.tunnel.stopFailed", "隧道停止失败：{0} {1}");
        // 更新编排（A8 / P5 步骤 1）
        StringCatalog.Register("app.update.assetInvalid", "资产包无效：{0}");
        StringCatalog.Register("app.update.assetApplyFailed", "资产替换失败（已回滚）：{0}");
        // 更新编排（A8+A10 / P5 步骤 2）
        StringCatalog.Register("app.update.notConfigured", "滚动更新未装配（宿主/生命周期/包索引依赖缺失）");
        StringCatalog.Register("app.update.packageNotInstalled", "{0} 版本 {1} 未安装（A16 下载校验后重试）");
        StringCatalog.Register("app.update.noActiveHost", "无活动 ModuleHost 宿主可替换");
        StringCatalog.Register("app.orchestrator.protocolIncompatible", "协议不兼容：要求 {0}，当前 {1}");
        StringCatalog.Register("app.orchestrator.hostNotFound", "宿主不存在：{0}");
        StringCatalog.Register("app.orchestrator.hostNotReady", "新宿主握手超时（已保留旧实例）");
    }

    /// <summary>快照存储不存在（{0}=快照名）。</summary>
    public static string SnapshotStoreMissing => StringCatalog.Get("app.snapshot.storeMissing");

    /// <summary>资产包无效（{0}=原因）。</summary>
    public static string AssetInvalid => StringCatalog.Get("app.update.assetInvalid");

    /// <summary>资产替换失败已回滚（{0}=异常消息）。</summary>
    public static string AssetApplyFailed => StringCatalog.Get("app.update.assetApplyFailed");

    /// <summary>快照 CAS 冲突。</summary>
    public static string SnapshotCasConflict => StringCatalog.Get("app.snapshot.casConflict");

    /// <summary>重复注册模块（{0}=模块标识）。</summary>
    public static string DuplicateModule => StringCatalog.Get("app.registry.duplicateModule");

    /// <summary>扩展模块重复注册（{0}=模块标识）。</summary>
    public static string DuplicateExtensionModule => StringCatalog.Get("app.registry.duplicateExtension");

    /// <summary>拉起 ModuleHost 失败（{0}=异常消息）。</summary>
    public static string ModuleHostSpawnFailed => StringCatalog.Get("app.orchestration.spawnFailed");

    /// <summary>握手失败：连接关闭。</summary>
    public static string IpcHandshakeClosed => StringCatalog.Get("app.ipc.handshakeClosed");

    /// <summary>握手被拒绝。</summary>
    public static string IpcHandshakeRejected => StringCatalog.Get("app.ipc.handshakeRejected");

    /// <summary>协议版本不兼容（{0}=服务端版本，{1}=客户端版本）。</summary>
    public static string IpcVersionMismatch => StringCatalog.Get("app.ipc.versionMismatch");

    /// <summary>连接失败（{0}=异常消息）。</summary>
    public static string IpcConnectFailed => StringCatalog.Get("app.ipc.connectFailed");

    /// <summary>会话不存在（{0}=会话 ID）。</summary>
    public static string IpcNoSession => StringCatalog.Get("app.ipc.noSession");

    /// <summary>调用超时未收到响应。</summary>
    public static string IpcCallTimeout => StringCatalog.Get("app.ipc.callTimeout");

    /// <summary>调用失败（{0}=异常消息）。</summary>
    public static string IpcCallFailed => StringCatalog.Get("app.ipc.callFailed");

    /// <summary>事件处理失败（Serilog 模板：{Type}/{Message}）。</summary>
    public static string EventHandlerFailed => StringCatalog.Get("app.events.handlerFailed");

    /// <summary>已有操作进行中（{0}=模块标识）。</summary>
    public static string ServiceBusy => StringCatalog.Get("app.service.busy");

    /// <summary>已在运行（{0}=模块标识，{1}=版本）。</summary>
    public static string ServiceAlreadyRunning => StringCatalog.Get("app.service.alreadyRunning");

    /// <summary>未运行（{0}=模块标识）。</summary>
    public static string ServiceNotRunning => StringCatalog.Get("app.service.notRunning");

    /// <summary>未安装（{0}=模块标识，{1}=版本）。</summary>
    public static string ServiceNotInstalled => StringCatalog.Get("app.service.notInstalled");

    /// <summary>缺少平台档案（{0}=模块标识）。</summary>
    public static string ServiceProfileMissing => StringCatalog.Get("app.service.profileMissing");

    /// <summary>启动失败（{0}=模块标识，{1}=异常消息）。</summary>
    public static string ServiceStartFailed => StringCatalog.Get("app.service.startFailed");

    /// <summary>启动后立即退出（{0}=模块标识，{1}=子进程 stderr 尾巴）。</summary>
    public static string ServiceExitedAfterStart => StringCatalog.Get("app.service.exitedAfterStart");

    /// <summary>秒退且子进程没有任何输出（作为 {1} 的占位文本）。</summary>
    public static string ServiceNoChildOutput => StringCatalog.Get("app.service.noChildOutput");

    /// <summary>特权端口缺少绑定能力（{0}=模块标识，{1}=端口列表，{2}=建议授权命令）。</summary>
    public static string ServicePrivilegedPortNeedsGrant => StringCatalog.Get("app.service.privilegedPortNeedsGrant");

    /// <summary>停止失败（{0}=模块名，{1}=异常消息）。</summary>
    public static string ServiceStopFailed => StringCatalog.Get("app.service.stopFailed");

    /// <summary>可执行文件不存在（{0}=模块名，{1}=期望路径，{2}=安装目录实际内容）。</summary>
    public static string ServiceBinMissing => StringCatalog.Get("app.service.binMissing");

    /// <summary>启动前置准备失败（{0}=模块名，{1}=原因）。</summary>
    public static string ServicePrepareFailed => StringCatalog.Get("app.service.prepareFailed");

    /// <summary>数据目录初始化失败（{0}=模块名，{1}=退出码，{2}=输出）。</summary>
    public static string ServiceInitializeFailed => StringCatalog.Get("app.service.initializeFailed");

    /// <summary>站点域名无效（{0}=域名）。</summary>
    public static string SiteInvalidName => StringCatalog.Get("app.site.invalidName");

    /// <summary>站点域名里的端口无效（{0}=原始输入）。</summary>
    public static string SiteInvalidPort => StringCatalog.Get("app.site.invalidPort");

    /// <summary>同名站点已存在（{0}=域名）。</summary>
    public static string SiteExists => StringCatalog.Get("app.site.exists");

    /// <summary>站点根目录不存在（{0}=路径）。</summary>
    public static string SiteRootMissing => StringCatalog.Get("app.site.rootMissing");

    /// <summary>写 hosts 被拒绝（{0}=hosts 路径；需要管理员权限）。</summary>
    public static string SiteHostsDenied => StringCatalog.Get("app.site.hostsDenied");

    /// <summary>站点不存在（{0}=域名）。</summary>
    public static string SiteNotFound => StringCatalog.Get("app.site.notFound");

    /// <summary>conf 校验失败（{0}=服务器，{1}=输出）。</summary>
    public static string SiteConfTestFailed => StringCatalog.Get("app.site.confTestFailed");


    /// <summary>phpMyAdmin 建站缺少 PHP 版本。</summary>
    public static string PmaPhpRequired => StringCatalog.Get("app.pma.phpRequired");

    /// <summary>phpMyAdmin 尚未安装。</summary>
    public static string PmaNotInstalled => StringCatalog.Get("app.pma.notInstalled");

    /// <summary>站点未启用隧道（{0}=域名）。</summary>
    public static string TunnelDisabled => StringCatalog.Get("app.tunnel.disabled");

    /// <summary>站点隧道已在运行（{0}=域名）。</summary>
    public static string TunnelAlreadyRunning => StringCatalog.Get("app.tunnel.alreadyRunning");

    /// <summary>隧道启动失败（{0}=域名，{1}=原因）。</summary>
    public static string TunnelStartFailed => StringCatalog.Get("app.tunnel.startFailed");

    /// <summary>站点隧道未运行（{0}=域名）。</summary>
    public static string TunnelNotRunning => StringCatalog.Get("app.tunnel.notRunning");

    /// <summary>隧道停止失败（{0}=域名，{1}=原因）。</summary>
    public static string TunnelStopFailed => StringCatalog.Get("app.tunnel.stopFailed");

    /// <summary>滚动更新未装配（依赖缺失）。</summary>
    public static string UpdateNotConfigured => StringCatalog.Get("app.update.notConfigured");

    /// <summary>新版本未安装（{0}=模块名，{1}=版本）。</summary>
    public static string PackageNotInstalled => StringCatalog.Get("app.update.packageNotInstalled");

    /// <summary>无活动 ModuleHost 宿主可替换。</summary>
    public static string NoActiveHost => StringCatalog.Get("app.update.noActiveHost");

    /// <summary>协议不兼容（{0}=要求范围，{1}=当前版本）。</summary>
    public static string ProtocolIncompatible => StringCatalog.Get("app.orchestrator.protocolIncompatible");

    /// <summary>宿主不存在（{0}=宿主标识）。</summary>
    public static string HostNotFound => StringCatalog.Get("app.orchestrator.hostNotFound");

    /// <summary>灰度未命中（{0}=模块，{1}=灰度百分比）。</summary>
    public static string NotInRollout => StringCatalog.Get("app.update.notInRollout");

    /// <summary>无回滚点（{0}=模块，无已安装旧版本可回滚）。</summary>
    public static string NoRollbackPoint => StringCatalog.Get("app.update.noRollbackPoint");

    /// <summary>新宿主握手超时（旧实例已保留）。</summary>
    public static string HostNotReady => StringCatalog.Get("app.orchestrator.hostNotReady");

    /// <summary>安装完成通知（{0}=模块，{1}=版本，{2}=解压目录）。</summary>
    public static string NotifyInstallDone => StringCatalog.Get("app.notify.installDone");

    /// <summary>安装失败通知（{0}=模块，{1}=版本，{2}=原因）。</summary>
    public static string NotifyInstallFailed => StringCatalog.Get("app.notify.installFailed");

    /// <summary>服务暂停通知（{0}=模块，{1}=PID）。</summary>
    public static string NotifyServicePaused => StringCatalog.Get("app.notify.servicePaused");

    /// <summary>服务恢复通知（{0}=模块，{1}=PID）。</summary>
    public static string NotifyServiceResumed => StringCatalog.Get("app.notify.serviceResumed");

    /// <summary>通知标题：安装完成。</summary>
    public static string NotifyTitleInstallDone => StringCatalog.Get("app.notify.title.installDone");

    /// <summary>通知标题：安装失败。</summary>
    public static string NotifyTitleInstallFailed => StringCatalog.Get("app.notify.title.installFailed");

    /// <summary>通知标题：服务已暂停。</summary>
    public static string NotifyTitleServicePaused => StringCatalog.Get("app.notify.title.servicePaused");

    /// <summary>通知标题：服务已恢复。</summary>
    public static string NotifyTitleServiceResumed => StringCatalog.Get("app.notify.title.serviceResumed");

    /// <summary>AI 模板名：环境诊断。</summary>
    public static string AiPromptDiagnose => StringCatalog.Get("app.ai.prompt.diagnose");

    /// <summary>AI 模板名：配置生成。</summary>
    public static string AiPromptConfig => StringCatalog.Get("app.ai.prompt.config");

    /// <summary>AI 模板名：命令解释。</summary>
    public static string AiPromptExplain => StringCatalog.Get("app.ai.prompt.explain");

    /// <summary>已处于暂停状态（{0}=模块）。</summary>
    public static string ServiceAlreadyPaused => StringCatalog.Get("app.service.alreadyPaused");

    /// <summary>未处于暂停状态（{0}=模块）。</summary>
    public static string ServiceNotPaused => StringCatalog.Get("app.service.notPaused");

    /// <summary>暂停失败（{0}=模块，{1}=原因）。</summary>
    public static string ServicePauseFailed => StringCatalog.Get("app.service.pauseFailed");

    /// <summary>恢复失败（{0}=模块，{1}=原因）。</summary>
    public static string ServiceResumeFailed => StringCatalog.Get("app.service.resumeFailed");
}
