using FlyEnv.Core.Localization;

namespace FlyEnv.Ui;

/// <summary>
/// P8 界面文案访问器（侧边栏 / 顶栏工具条 / 托盘与系统菜单 / 全局页）。
/// 文案正文在 <c>Lang/*.json</c>（见 <see cref="LanguagePacks"/>），本文件只保留强类型 getter。
/// </summary>
internal static partial class UiStrings
{
    // ---- 顶栏工具条 ----
    public static string ToolbarStartAll => StringCatalog.Get("ui.toolbar.startAll");
    public static string ToolbarStopAll => StringCatalog.Get("ui.toolbar.stopAll");
    public static string ToolbarAppLog => StringCatalog.Get("ui.toolbar.appLog");
    public static string ToolbarExit => StringCatalog.Get("ui.toolbar.exit");
    public static string ToolbarCollapse => StringCatalog.Get("ui.toolbar.collapse");
    public static string ToolbarGroupDo => StringCatalog.Get("ui.toolbar.groupDo");
    public static string ToolbarExpand => StringCatalog.Get("ui.toolbar.expand");

    // ---- 侧边栏（v2：搜索与空结果） ----
    public static string SidebarSearch => StringCatalog.Get("ui.sidebar.search");
    public static string SidebarNoMatch => StringCatalog.Get("ui.sidebar.noMatch");
    public static string NotifyDismiss => StringCatalog.Get("ui.notify.dismiss");
    public static string ConfirmExit => StringCatalog.Get("ui.confirm.exit");
    public static string ConfirmTitle => StringCatalog.Get("ui.confirm.title");
    public static string ConfirmUntrusted => StringCatalog.Get("ui.confirm.untrusted");
    public static string ConfirmUntrustedTitle => StringCatalog.Get("ui.confirm.untrustedTitle");
    public static string StatusCancelled => StringCatalog.Get("ui.status.cancelled");

    /// <summary>分类显示名（未收录回退分类名本身）。</summary>
    public static string CategoryName(string category)
    {
        var key = $"ui.group.{ToKebab(category)}";
        var text = StringCatalog.Get(key);
        return text == key ? category : text;
    }

    /// <summary>全局分组显示名。</summary>
    public static string GroupGlobal => StringCatalog.Get("ui.group.global");

    // ---- 模块主视图 ----
    public static string TabConfig => StringCatalog.Get("ui.tab.config");
    public static string TabLog => StringCatalog.Get("ui.tab.log");
    public static string TabErrorLog => StringCatalog.Get("ui.tab.errorLog");
    public static string TabAccessLog => StringCatalog.Get("ui.tab.accessLog");
    public static string ModuleNotInstalled => StringCatalog.Get("ui.module.notInstalled");
    public static string ModuleInstalled => StringCatalog.Get("ui.module.installed");
    public static string ModuleRunning => StringCatalog.Get("ui.module.running");
    public static string ModuleStopped => StringCatalog.Get("ui.module.stopped");
    public static string ModuleStartFailed => StringCatalog.Get("ui.module.startFailed");
    public static string ModuleStopFailed => StringCatalog.Get("ui.module.stopFailed");
    public static string ModuleAllStarted => StringCatalog.Get("ui.module.allStarted");
    public static string ModuleAllStopped => StringCatalog.Get("ui.module.allStopped");
    public static string ModuleOpsFailed => StringCatalog.Get("ui.module.opsFailed");

    // ---- 包管理页：本地导入 ----
    public static string PkgBtnImport => StringCatalog.Get("ui.pkg.btn.import");
    public static string PkgImportFilter => StringCatalog.Get("ui.pkg.importFilter");
    public static string PkgBtnOpenDownloads => StringCatalog.Get("ui.pkg.btn.openDownloads");
    public static string StatusImportMissing => StringCatalog.Get("ui.pkg.importMissing");
    public static string StatusImported => StringCatalog.Get("ui.pkg.imported");
    public static string StatusImportFailed => StringCatalog.Get("ui.pkg.importFailed");

    // ---- 包管理页：空态 ----
    public static string PkgNoVersions => StringCatalog.Get("ui.pkg.noVersions");
    public static string PkgNoVersionsHint => StringCatalog.Get("ui.pkg.noVersionsHint");
    public static string PkgEmptyHint => StringCatalog.Get("ui.pkg.emptyHint");

    // ---- 服务管理页：定位入口 ----
    public static string BtnOpenLogsDir => StringCatalog.Get("ui.btn.openLogsDir");
    public static string BtnOpenConfigDir => StringCatalog.Get("ui.btn.openConfigDir");
    public static string BtnOpenInstallDir => StringCatalog.Get("ui.btn.openInstallDir");
    public static string BtnRestart => StringCatalog.Get("ui.btn.restart");
    public static string BtnUninstall => StringCatalog.Get("ui.btn.uninstall");
    public static string StatusUninstalled => StringCatalog.Get("ui.status.uninstalled");
    public static string StatusUninstallFailed => StringCatalog.Get("ui.status.uninstallFailed");
    // 复制下载地址成功：原版点库名就复制并弹「复制成功」，这条对齐它。
    public static string StatusCopiedUrl => StringCatalog.Get("ui.status.copiedUrl");
    public static string ServicePorts => StringCatalog.Get("ui.service.ports");
    public static string StatusOpenFailed => StringCatalog.Get("ui.status.openFailed");

    // ---- 托盘 / 系统菜单 ----
    public static string TrayShow => StringCatalog.Get("ui.tray.show");
    public static string TrayStartAll => StringCatalog.Get("ui.tray.startAll");
    public static string TrayStopAll => StringCatalog.Get("ui.tray.stopAll");
    public static string TrayQuit => StringCatalog.Get("ui.tray.quit");
    public static string MenuAbout => StringCatalog.Get("ui.menu.about");
    public static string MenuHide => StringCatalog.Get("ui.menu.hide");
    public static string MenuQuit => StringCatalog.Get("ui.menu.quit");
    public static string MenuLogCenter => StringCatalog.Get("ui.menu.logCenter");
    public static string MenuUpdate => StringCatalog.Get("ui.menu.update");

    // ---- 站点管理 ----
    public static string SiteTab => StringCatalog.Get("ui.site.tab");
    public static string SiteHeader => StringCatalog.Get("ui.site.header");
    public static string SiteNameWatermark => StringCatalog.Get("ui.site.nameWatermark");
    public static string SiteRootWatermark => StringCatalog.Get("ui.site.rootWatermark");
    public static string SiteBtnCreate => StringCatalog.Get("ui.site.btn.create");
    public static string SiteBtnSave => StringCatalog.Get("ui.site.btn.save");
    public static string SiteBtnCancel => StringCatalog.Get("ui.site.btn.cancel");
    public static string SiteBtnEdit => StringCatalog.Get("ui.site.btn.edit");
    public static string SiteBtnDelete => StringCatalog.Get("ui.site.btn.delete");
    public static string SiteInvalid => StringCatalog.Get("ui.site.invalid");
    public static string SiteNotFound => StringCatalog.Get("ui.site.notFound");
    public static string SiteCreated => StringCatalog.Get("ui.site.created");
    public static string SiteEditing => StringCatalog.Get("ui.site.editing");
    public static string SiteUpdated => StringCatalog.Get("ui.site.updated");
    public static string SiteDeleted => StringCatalog.Get("ui.site.deleted");
    public static string SiteCreateFailed => StringCatalog.Get("ui.site.createFailed");
    public static string SiteUpdateFailed => StringCatalog.Get("ui.site.updateFailed");
    public static string SiteDeleteFailed => StringCatalog.Get("ui.site.deleteFailed");
    public static string SiteUseSsl => StringCatalog.Get("ui.site.useSsl");
    public static string SiteUseSslHint => StringCatalog.Get("ui.site.useSslHint");

    // ---- 启动组 ----
    public static string SiteGroupTitle => StringCatalog.Get("ui.startupGroup.title");
    public static string SiteGroupHint => StringCatalog.Get("ui.startupGroup.hint");
    public static string SiteGroupBtnStart => StringCatalog.Get("ui.startupGroup.btn.start");
    public static string SiteGroupBtnSave => StringCatalog.Get("ui.startupGroup.btn.save");
    public static string SiteGroupStarted => StringCatalog.Get("ui.startupGroup.started");
    public static string SiteGroupSaved => StringCatalog.Get("ui.startupGroup.saved");
    public static string SiteGroupSaveFailed => StringCatalog.Get("ui.startupGroup.saveFailed");

    // ---- 标题栏 ----
    public static string TitleBarMinimize => StringCatalog.Get("ui.titlebar.minimize");
    public static string TitleBarMaximize => StringCatalog.Get("ui.titlebar.maximize");
    public static string TitleBarClose => StringCatalog.Get("ui.titlebar.close");

    // ---- 设置页 ----
    public static string SettingsGeneral => StringCatalog.Get("ui.settings.general");
    public static string SettingsAppearance => StringCatalog.Get("ui.settings.appearance");
    public static string SettingsConfig => StringCatalog.Get("ui.settings.config");
    public static string SettingsCloseToTray => StringCatalog.Get("ui.settings.closeToTray");
    public static string SettingsAutoHide => StringCatalog.Get("ui.settings.autoHide");
    public static string SettingsAutoHideHint => StringCatalog.Get("ui.settings.autoHideHint");
    public static string SettingsStartServicesOnLaunch => StringCatalog.Get("ui.settings.startServicesOnLaunch");
    public static string SettingsProxy => StringCatalog.Get("ui.settings.proxy");
    public static string SettingsModuleVisibility => StringCatalog.Get("ui.settings.moduleVisibility");
    public static string SettingsAutoCheckUpdates => StringCatalog.Get("ui.settings.autoCheckUpdates");
    public static string SettingsUiFont => StringCatalog.Get("ui.settings.uiFont");
    public static string SettingsUiFontRestartHint => StringCatalog.Get("ui.settings.uiFontRestartHint");
    public static string SettingsCodeFont => StringCatalog.Get("ui.settings.codeFont");
    public static string SettingsCodeFontSize => StringCatalog.Get("ui.settings.codeFontSize");
    public static string SettingsCodeFontHint => StringCatalog.Get("ui.settings.codeFontHint");
    public static string AboutLicenses => StringCatalog.Get("ui.about.licenses");
    public static string SettingsLaunchOnStartup => StringCatalog.Get("ui.settings.launchOnStartup");
    public static string SettingsLanguage => StringCatalog.Get("ui.settings.language");
    public static string SettingsLanguageRestartHint => StringCatalog.Get("ui.settings.languageRestartHint");
    public static string SettingsLogsDir => StringCatalog.Get("ui.settings.logsDir");
    public static string SettingsDownloadsDir => StringCatalog.Get("ui.settings.downloadsDir");
    public static string SettingsDownloadsDirHint => StringCatalog.Get("ui.settings.downloadsDirHint");
    public static string SettingsDownloadsDirCurrent => StringCatalog.Get("ui.settings.downloadsDirCurrent");
    public static string SettingsTheme => StringCatalog.Get("ui.settings.theme");
    public static string SettingsThemeLight => StringCatalog.Get("ui.settings.theme.light");
    public static string SettingsThemeDark => StringCatalog.Get("ui.settings.theme.dark");
    public static string SettingsThemeSystem => StringCatalog.Get("ui.settings.theme.system");
    public static string SettingsBtnOpen => StringCatalog.Get("ui.settings.btn.open");
    public static string SettingsBtnSave => StringCatalog.Get("ui.settings.btn.save");
    public static string SettingsBtnDefault => StringCatalog.Get("ui.settings.btn.default");
    public static string SettingsBtnSaveAs => StringCatalog.Get("ui.settings.btn.saveAs");
    public static string SettingsSaved => StringCatalog.Get("ui.settings.saved");
    public static string SettingsSavedRestart => StringCatalog.Get("ui.settings.savedRestart");
    public static string SettingsConfigSaved => StringCatalog.Get("ui.settings.configSaved");
    public static string SettingsConfigOpened => StringCatalog.Get("ui.settings.configOpened");
    public static string SettingsConfigDefault => StringCatalog.Get("ui.settings.configDefault");
    public static string SettingsInvalidConfig => StringCatalog.Get("ui.settings.invalidConfig");

    // ---- 日志中心 ----
    public static string LogFilterModule => StringCatalog.Get("ui.log.filterModule");
    public static string LogFilterLevel => StringCatalog.Get("ui.log.filterLevel");
    public static string LogFilterKeyword => StringCatalog.Get("ui.log.filterKeyword");
    public static string LogBtnTail => StringCatalog.Get("ui.log.btn.tail");
    public static string LogBtnPause => StringCatalog.Get("ui.log.btn.pause");
    public static string LogBtnOpen => StringCatalog.Get("ui.log.btn.open");
    public static string LogBtnRefresh => StringCatalog.Get("ui.log.btn.refresh");
    public static string LogNoLogs => StringCatalog.Get("ui.log.noLogs");
    public static string LogNoLogsHint => StringCatalog.Get("ui.log.noLogsHint");
    public static string LogRows => StringCatalog.Get("ui.log.rows");

    // ---- 更新页 ----
    public static string UpdateCurrent => StringCatalog.Get("ui.update.current");
    public static string UpdateAvailable => StringCatalog.Get("ui.update.available");
    public static string UpdateBtnCheck => StringCatalog.Get("ui.update.btn.check");
    public static string UpdateBtnInstall => StringCatalog.Get("ui.update.btn.install");
    public static string UpdateChecking => StringCatalog.Get("ui.update.checking");
    public static string UpdateLatest => StringCatalog.Get("ui.update.latest");
    public static string UpdateFound => StringCatalog.Get("ui.update.found");
    public static string UpdateCheckFailed => StringCatalog.Get("ui.update.checkFailed");
    public static string UpdateDownloading => StringCatalog.Get("ui.update.downloading");
    public static string UpdateReady => StringCatalog.Get("ui.update.ready");
    public static string UpdateFailed => StringCatalog.Get("ui.update.failed");
    public static string UpdateFailedShort => StringCatalog.Get("ui.update.failedShort");

    // ---- 关于页 ----
    public static string AboutAppVersion => StringCatalog.Get("ui.about.appVersion");
    public static string AboutFramework => StringCatalog.Get("ui.about.framework");
    public static string AboutModules => StringCatalog.Get("ui.about.modules");
    public static string AboutCategories => StringCatalog.Get("ui.about.categories");
    public static string AboutCopyright => StringCatalog.Get("ui.about.copyright");
    public static string AboutDemoReference => StringCatalog.Get("ui.about.demoReference");

    // ---- 状态栏 ----
    public static string StatusOverallHealth => StringCatalog.Get("ui.status.overallHealth");
    public static string StatusModuleSummary => StringCatalog.Get("ui.status.moduleSummary");
    public static string StatusVersion => StringCatalog.Get("ui.status.version");

    // ---- 服务总览 ----
    public static string OverviewTitle => StringCatalog.Get("ui.overview.title");
    public static string OverviewSummary => StringCatalog.Get("ui.overview.summary");
    public static string OverviewEmpty => StringCatalog.Get("ui.overview.empty");
    public static string OverviewEmptyHint => StringCatalog.Get("ui.overview.emptyHint");
    public static string OverviewColVersion => StringCatalog.Get("ui.overview.col.version");
    public static string OverviewColPid => StringCatalog.Get("ui.overview.col.pid");
    public static string OverviewColPorts => StringCatalog.Get("ui.overview.col.ports");
    public static string OverviewRunStateRunning => StringCatalog.Get("ui.overview.runState.running");
    public static string OverviewRunStateStarting => StringCatalog.Get("ui.overview.runState.starting");
    public static string OverviewRunStateStopping => StringCatalog.Get("ui.overview.runState.stopping");
    public static string OverviewRunStateCrashed => StringCatalog.Get("ui.overview.runState.crashed");
    public static string OverviewRunStateAdopted => StringCatalog.Get("ui.overview.runState.adopted");
    public static string OverviewRunStateStopped => StringCatalog.Get("ui.overview.runState.stopped");
    public static string OverviewRunStatePaused => StringCatalog.Get("ui.overview.runState.paused");
    public static string OverviewRunStateNotInstalled => StringCatalog.Get("ui.overview.runState.notInstalled");

    // ---- PHP 扩展管理（扩展位 ext:php-ext）----
    public static string PhpExtTitle => StringCatalog.Get("ui.phpExt.title");
    public static string PhpExtColName => StringCatalog.Get("ui.phpExt.col.name");
    public static string PhpExtColKind => StringCatalog.Get("ui.phpExt.col.kind");
    public static string PhpExtColState => StringCatalog.Get("ui.phpExt.col.state");
    public static string PhpExtStateEnabled => StringCatalog.Get("ui.phpExt.state.enabled");
    public static string PhpExtStateDisabled => StringCatalog.Get("ui.phpExt.state.disabled");
    public static string PhpExtKindExtension => StringCatalog.Get("ui.phpExt.kind.extension");
    public static string PhpExtKindZend => StringCatalog.Get("ui.phpExt.kind.zend");
    public static string PhpExtBtnEnable => StringCatalog.Get("ui.phpExt.btnEnable");
    public static string PhpExtBtnDisable => StringCatalog.Get("ui.phpExt.btnDisable");
    public static string PhpExtBtnRefresh => StringCatalog.Get("ui.phpExt.btnRefresh");
    public static string PhpExtBtnSave => StringCatalog.Get("ui.phpExt.btnSave");
    public static string PhpExtVersion => StringCatalog.Get("ui.phpExt.version");
    public static string PhpExtIni => StringCatalog.Get("ui.phpExt.ini");
    public static string PhpExtHint => StringCatalog.Get("ui.phpExt.hint");
    public static string PhpExtNoIni => StringCatalog.Get("ui.phpExt.noIni");
    public static string PhpExtSaved => StringCatalog.Get("ui.phpExt.saved");
    public static string PhpExtEmpty => StringCatalog.Get("ui.phpExt.empty");
    public static string StatusSaveFailed => StringCatalog.Get("ui.status.saveFailed");

    // 枚举名 → camelCase（WebServer → webServer；与 demo aside.json 键一致）。
    private static string ToKebab(string value)
    {
        if (string.IsNullOrEmpty(value) || char.IsLower(value[0]))
            return value;
        return char.ToLowerInvariant(value[0]) + value[1..];
    }
}
