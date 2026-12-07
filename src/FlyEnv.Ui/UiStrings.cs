using FlyEnv.Core.Localization;

namespace FlyEnv.Ui;

/// <summary>
/// UI 显示文本字典（i18n 就绪：key → zh-CN 默认值，经 Core StringCatalog）。
/// 按钮、状态提示、占位文案、窗口标题统一于此；新增语言仅需在静态构造追加 Register。
/// P8 界面文案经 partial 文件 <see cref="UiStringsP8"/> 追加（侧边栏/托盘/全局页）。
/// </summary>
internal static partial class UiStrings
{
    // 文案正文在 Lang/*.json（首次访问本类时按 culture 注册；缺失 key 回退 zh-CN）。
    static UiStrings() => LanguagePacks.LoadAll();

    public static string WindowTitle => StringCatalog.Get("ui.window.title");

    /// <summary>刷新版本按钮。</summary>
    public static string BtnRefresh => StringCatalog.Get("ui.btn.refresh");

    /// <summary>安装选中版本按钮。</summary>
    public static string BtnInstall => StringCatalog.Get("ui.btn.install");

    /// <summary>初始就绪状态。</summary>
    public static string StatusReady => StringCatalog.Get("ui.status.ready");

    /// <summary>查询中（{0}=模块名）。</summary>
    public static string StatusFetching => StringCatalog.Get("ui.status.fetching");

    /// <summary>查询完成（{0}=版本数）。</summary>
    public static string StatusFetched => StringCatalog.Get("ui.status.fetched");

    /// <summary>查询失败（{0}=异常消息）。</summary>
    public static string StatusFetchFailed => StringCatalog.Get("ui.status.fetchFailed");

    /// <summary>未选择版本提示。</summary>
    public static string StatusSelectFirst => StringCatalog.Get("ui.status.selectFirst");

    /// <summary>下载中。</summary>
    public static string StatusDownloading => StringCatalog.Get("ui.status.downloading");

    /// <summary>下载完成，解压中。</summary>
    public static string StatusExtracting => StringCatalog.Get("ui.status.extracting");

    /// <summary>下载错误（{0}=错误消息）。</summary>
    public static string StatusDownloadError => StringCatalog.Get("ui.status.downloadError");

    /// <summary>安装成功（{0}=解压目录）。</summary>
    public static string StatusInstalled => StringCatalog.Get("ui.status.installed");

    /// <summary>安装失败（{0}=错误消息）。</summary>
    public static string StatusInstallFailed => StringCatalog.Get("ui.status.installFailed");

    /// <summary>安装异常（{0}=异常消息）。</summary>
    public static string StatusInstallError => StringCatalog.Get("ui.status.installError");

    /// <summary>版本项状态徽章：已下载。</summary>
    public static string BadgeDownloaded => StringCatalog.Get("ui.badge.downloaded");

    /// <summary>版本项状态徽章：已安装。</summary>
    public static string BadgeInstalled => StringCatalog.Get("ui.badge.installed");

    /// <summary>右侧详情区默认占位文案。</summary>
    public static string PlaceholderDetail => StringCatalog.Get("ui.detail.placeholder");

    /// <summary>降级占位说明文案。</summary>
    public static string PlaceholderDetailHint => StringCatalog.Get("ui.detail.placeholderHint");

    /// <summary>组合根未注入错误模板（{0}=依赖类型名）。</summary>
    public static string DiNotInjected => StringCatalog.Get("ui.di.notInjected");

    /// <summary>包管理页签标题。</summary>
    public static string TabModules => StringCatalog.Get("ui.tab.modules");
    public static string TabPackages => StringCatalog.Get("ui.tab.packages");

    /// <summary>服务管理页签标题。</summary>
    public static string TabService => StringCatalog.Get("ui.tab.service");

    /// <summary>通用确认按钮（确认对话框缺省值）。</summary>
    public static string BtnOk => StringCatalog.Get("ui.btn.ok");

    /// <summary>通用取消按钮（确认对话框缺省值）。</summary>
    public static string BtnCancel => StringCatalog.Get("ui.btn.cancel");

    /// <summary>启动按钮。</summary>
    public static string BtnStart => StringCatalog.Get("ui.btn.start");

    /// <summary>停止按钮。</summary>
    public static string BtnStop => StringCatalog.Get("ui.btn.stop");

    /// <summary>加载日志按钮。</summary>
    public static string BtnLoadLogs => StringCatalog.Get("ui.btn.loadLogs");

    /// <summary>加载配置按钮。</summary>
    public static string BtnLoadConfig => StringCatalog.Get("ui.btn.loadConfig");

    /// <summary>保存配置按钮。</summary>
    public static string BtnSaveConfig => StringCatalog.Get("ui.btn.saveConfig");

    /// <summary>无已安装版本提示。</summary>
    public static string StatusNoInstalled => StringCatalog.Get("ui.status.noInstalled");

    /// <summary>启动成功。</summary>
    public static string StatusStarted => StringCatalog.Get("ui.status.started");

    /// <summary>启动失败（{0}=错误消息）。</summary>
    public static string StatusStartFailed => StringCatalog.Get("ui.status.startFailed");

    /// <summary>停止成功。</summary>
    public static string StatusStopped => StringCatalog.Get("ui.status.stopped");

    /// <summary>停止失败（{0}=错误消息）。</summary>
    public static string StatusStopFailed => StringCatalog.Get("ui.status.stopFailed");

    /// <summary>无日志文件提示。</summary>
    public static string StatusNoLogs => StringCatalog.Get("ui.status.noLogs");

    /// <summary>未定位到配置文件提示。</summary>
    public static string StatusNoConfig => StringCatalog.Get("ui.status.noConfig");

    /// <summary>配置已保存（{0}=路径）。</summary>
    public static string StatusConfigSaved => StringCatalog.Get("ui.status.configSaved");

    /// <summary>配置过大未加载（{0}=大小）。</summary>
    public static string StatusConfigTooLarge => StringCatalog.Get("ui.status.configTooLarge");

    /// <summary>配置疑似非 UTF-8，禁止保存。</summary>
    public static string StatusConfigLossy => StringCatalog.Get("ui.status.configLossy");

    /// <summary>运行态摘要（{0}=PID，{1}=版本）。</summary>
    public static string ServicePid => StringCatalog.Get("ui.service.pid");

    /// <summary>诊断中心页签标题。</summary>
    public static string TabDiagnostics => StringCatalog.Get("ui.tab.diagnostics");

    /// <summary>审计查询页签标题。</summary>
    public static string TabAudit => StringCatalog.Get("ui.tab.audit");

    /// <summary>健康矩阵区标题。</summary>
    public static string DiagMatrixHeader => StringCatalog.Get("ui.diag.matrixHeader");

    /// <summary>内存曲线区标题。</summary>
    public static string DiagCurveHeader => StringCatalog.Get("ui.diag.curveHeader");

    /// <summary>告警流区标题。</summary>
    public static string DiagAlertsHeader => StringCatalog.Get("ui.diag.alertsHeader");

    /// <summary>诊断中心手动刷新按钮。</summary>
    public static string DiagBtnRefresh => StringCatalog.Get("ui.diag.btn.refresh");

    /// <summary>告警行定位入口按钮（跳模块日志尾部）。</summary>
    public static string DiagBtnLogs => StringCatalog.Get("ui.diag.btn.logs");

    /// <summary>回看窗口标签。</summary>
    public static string DiagLookback => StringCatalog.Get("ui.diag.lookback");

    /// <summary>回看时长选项（{0}=分钟数）。</summary>
    public static string DiagMinutes => StringCatalog.Get("ui.diag.minutes");

    /// <summary>曲线 X 轴右端「现在」标注。</summary>
    public static string DiagNow => StringCatalog.Get("ui.diag.now");

    /// <summary>无告警占位。</summary>
    public static string DiagNoAlerts => StringCatalog.Get("ui.diag.noAlerts");

    /// <summary>无曲线占位。</summary>
    public static string DiagNoCurve => StringCatalog.Get("ui.diag.noCurve");

    /// <summary>无运行服务占位。</summary>
    public static string DiagNoRunning => StringCatalog.Get("ui.diag.noRunning");

    /// <summary>诊断页「运行权限」标签。</summary>
    public static string DiagPrivilegeLabel => StringCatalog.Get("ui.diag.privilege");

    /// <summary>运行权限：已是管理员。</summary>
    public static string DiagPrivilegeElevated => StringCatalog.Get("ui.diag.privilegeElevated");

    /// <summary>运行权限：标准用户（提权项会请求确认）。</summary>
    public static string DiagPrivilegeStandard => StringCatalog.Get("ui.diag.privilegeStandard");

    /// <summary>运行权限：标准用户且平台不支持提权。</summary>
    public static string DiagPrivilegeUnsupported => StringCatalog.Get("ui.diag.privilegeUnsupported");

    /// <summary>审计类别过滤标签。</summary>
    public static string AuditCategoryLabel => StringCatalog.Get("ui.audit.category");

    /// <summary>审计模块过滤标签。</summary>
    public static string AuditModuleLabel => StringCatalog.Get("ui.audit.module");

    /// <summary>审计结果时间列表头。</summary>
    public static string AuditTimeLabel => StringCatalog.Get("ui.audit.time");

    /// <summary>审计结果动作列表头。</summary>
    public static string AuditActionLabel => StringCatalog.Get("ui.audit.action");

    /// <summary>审计结果明细列表头。</summary>
    public static string AuditDetailLabel => StringCatalog.Get("ui.audit.detail");

    /// <summary>下拉「全部」选项。</summary>
    public static string AuditAll => StringCatalog.Get("ui.audit.all");

    /// <summary>审计查询按钮。</summary>
    public static string AuditBtnQuery => StringCatalog.Get("ui.audit.btn.query");

    /// <summary>查询结果条数（{0}=条数）。</summary>
    public static string AuditRows => StringCatalog.Get("ui.audit.rows");

    /// <summary>查询失败（{0}=消息）。</summary>
    public static string AuditQueryFailed => StringCatalog.Get("ui.audit.queryFailed");

    /// <summary>无匹配记录。</summary>
    public static string AuditNoMatch => StringCatalog.Get("ui.audit.noMatch");
}
