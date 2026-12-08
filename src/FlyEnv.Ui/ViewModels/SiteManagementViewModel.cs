using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FlyEnv.Application.Packages;
using FlyEnv.Application.Sites;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.PackageContracts;
using FlyEnv.Core.Sites;
using FlyEnv.Core.Utilities;

namespace FlyEnv.Ui.ViewModels;

/// <summary>
/// 站点管理视图模型（P8 界面 02 扩展位：WebServer 分类 → 站点页签）。
/// 站点列表 + 新建（名称/根目录/类型/端口/SSL）+ 编辑（改域名/端口/根目录/类型/SSL）+ 删除。
/// <para>
/// 编辑走同一个表单：点某行「编辑」→ 字段灌入表单 + 主按钮变成「保存修改」。
/// 为什么不弹新窗口：站点字段不多，为它们再开一扇窗只会让"改端口"变成"找按钮"；
/// 复用一个表单也让"新建/编辑"两套校验不会走偏。
/// </para>
/// VM 无 Avalonia 依赖，可单测。
/// </summary>
public sealed partial class SiteManagementViewModel : ObservableObject
{
    private readonly ISiteAdmin _sites;
    private readonly PackageManager? _packages;

    /// <summary>站点行（展示态）。</summary>
    public sealed record SiteRow(
        string Name, string Type, string? PhpVersion, int Port, int SslPort, string Root, bool UseSsl);

    /// <summary>站点列表（ListSites 快照）。</summary>
    public ObservableCollection<SiteRow> Sites { get; } = new();

    /// <summary>站点类型选项。</summary>
    public IReadOnlyList<string> TypeChoices { get; } = new[] { "static", "php", "node" };

    /// <summary>已安装 PHP 版本（站点服务关联：php 站点用它选 PHP-FPM）。</summary>
    public ObservableCollection<string> PhpVersions { get; } = new();

    /// <summary>表单：站点名称（域名）。新建与编辑共用。</summary>
    [ObservableProperty]
    private string _name = string.Empty;

    /// <summary>表单：站点根目录。</summary>
    [ObservableProperty]
    private string _root = string.Empty;

    /// <summary>表单：站点类型。</summary>
    [ObservableProperty]
    private string _siteType = "static";

    /// <summary>表单：Web 端口。</summary>
    [ObservableProperty]
    private int _port = 80;

    /// <summary>表单：关联的 PHP 版本（php 站点生效）。</summary>
    [ObservableProperty]
    private string? _phpVersion;

    /// <summary>配置编辑器当前站点（null=未打开）。</summary>
    [ObservableProperty]
    private string? _configSiteName;

    /// <summary>配置编辑器文本（该站点的 vhost conf）。</summary>
    [ObservableProperty]
    private string? _configText;

    /// <summary>是否正在展示站点配置。</summary>
    public bool IsShowingConfig => !string.IsNullOrEmpty(ConfigSiteName);

    /// <summary>跳过 hosts 写入（无管理员权限时用；域名需自行解析）。</summary>
    [ObservableProperty]
    private bool _skipHosts;

    /// <summary>表单：启用 HTTPS（自动签发自签证书）。</summary>
    [ObservableProperty]
    private bool _useSsl;

    /// <summary>状态文本。</summary>
    [ObservableProperty]
    private string _statusText = string.Empty;

    /// <summary>
    /// 正在编辑的站点名（null=新建模式）。
    /// 它同时是「提交时改的是哪一条」的锚点：改名成功后要跟着更新，否则下一次保存会拿旧名去找站点（找不到）。
    /// </summary>
    [ObservableProperty]
    private string? _editingName;

    /// <summary>是否处于编辑模式（表单主按钮文案随之切换）。</summary>
    public bool IsEditing => !string.IsNullOrEmpty(EditingName);

    /// <summary>表单主按钮文案：新建=创建站点，编辑=保存修改。</summary>
    public string PrimaryButtonText => IsEditing ? UiStrings.SiteBtnSave : UiStrings.SiteBtnCreate;

    /// <summary>构造站点管理 VM。</summary>
    /// <param name="sites">站点管理面（A15 数据面）。</param>
    /// <param name="packages">软件包管理器（读已装 PHP 版本；null=不提供版本下拉）。</param>
    public SiteManagementViewModel(ISiteAdmin sites, PackageManager? packages = null)
    {
        _sites = sites;
        _packages = packages;
        Refresh();
    }

    partial void OnEditingNameChanged(string? value)
    {
        OnPropertyChanged(nameof(IsEditing));
        OnPropertyChanged(nameof(PrimaryButtonText));
    }

    partial void OnConfigSiteNameChanged(string? value) => OnPropertyChanged(nameof(IsShowingConfig));

    /// <summary>刷新站点列表。</summary>
    [RelayCommand]
    private void Refresh()
    {
        Sites.Clear();
        foreach (var s in _sites.ListSites())
            Sites.Add(new SiteRow(s.Name, s.Type, s.PhpVersion, s.Port, s.SslPort, s.Root, s.Ssl.UseSsl));
    }

    /// <summary>刷新已安装 PHP 版本（View 初始化时调一次）。</summary>
    [RelayCommand]
    private async Task RefreshPhpVersionsAsync()
    {
        if (_packages is null)
            return;
        var entries = await _packages.ListAsync(ModuleFlags.Php, CancellationToken.None).ConfigureAwait(true);
        PhpVersions.Clear();
        foreach (var v in entries
                     .Where(e => e.State == PackageState.Installed)
                     .Select(e => e.Identity.Version)
                     .Distinct(StringComparer.Ordinal)
                     .OrderByDescending(v => v, SemVersionComparer.Instance))
            PhpVersions.Add(v);
    }

    /// <summary>预览站点：用系统浏览器打开 http(s)://域名（默认端口省略）。</summary>
    [RelayCommand]
    private void Preview(SiteRow? row)
    {
        if (row is null)
            return;
        var (scheme, port) = row.UseSsl ? ("https", row.SslPort) : ("http", row.Port);
        var url = $"{scheme}://{row.Name}" + (port is 80 or 443 ? string.Empty : ":" + port);
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            StatusText = string.Format(CultureInfo.CurrentCulture, UiStrings.StatusOpenFailed, ex.Message);
        }
    }

    /// <summary>打开站点配置：读取生成的 vhost conf 到编辑器。</summary>
    [RelayCommand]
    private void ShowConfig(SiteRow? row)
    {
        if (row is null)
            return;
        var text = _sites.GetVhostConfig(row.Name);
        if (text is null)
        {
            StatusText = string.Format(CultureInfo.CurrentCulture, UiStrings.StatusOpenFailed, row.Name);
            return;
        }
        ConfigSiteName = row.Name;
        ConfigText = text;
        StatusText = string.Empty;
    }

    /// <summary>关闭配置编辑器。</summary>
    [RelayCommand]
    private void CloseConfig()
    {
        ConfigSiteName = null;
        ConfigText = null;
    }

    /// <summary>保存手动编辑的 vhost conf（nginx -t 失败会回滚）。</summary>
    [RelayCommand]
    private async Task SaveConfigAsync()
    {
        if (ConfigSiteName is not { Length: > 0 } name || ConfigText is null)
            return;
        var result = await _sites.SaveVhostConfigAsync(name, ConfigText, CancellationToken.None)
            .ConfigureAwait(true);
        StatusText = result.Succeeded
            ? string.Format(CultureInfo.CurrentCulture, UiStrings.SiteUpdated, name)
            : FailureText.TextPlain(UiStrings.SiteUpdateFailed, result.Error);
    }

    /// <summary>
    /// 进入编辑：把该站点的**当前定义**灌进表单。
    /// 从协调器读定义而不是用行上的四个字段——行只是展示投影，SSLPHP/别名等字段行上没有，
    /// 用行数据拼表单会在保存时把它们抹掉。
    /// </summary>
    /// <param name="row">被点「编辑」的站点行。</param>
    [RelayCommand]
    private void Edit(SiteRow? row)
    {
        if (row is null)
            return;
        var spec = _sites.FindSite(row.Name);
        if (spec is null)
        {
            StatusText = string.Format(CultureInfo.CurrentCulture, UiStrings.SiteNotFound, row.Name);
            Refresh();
            return;
        }
        Name = spec.Name;
        Root = spec.Root;
        SiteType = string.IsNullOrWhiteSpace(spec.Type) ? "static" : spec.Type;
        Port = spec.Port;
        PhpVersion = spec.PhpVersion;
        UseSsl = spec.Ssl.UseSsl;
        EditingName = spec.Name;
        StatusText = string.Format(CultureInfo.CurrentCulture, UiStrings.SiteEditing, spec.Name);
    }

    /// <summary>退出编辑模式（表单内容保留，方便另存为新建）。</summary>
    [RelayCommand]
    private void CancelEdit()
    {
        EditingName = null;
        StatusText = string.Empty;
    }

    /// <summary>提交表单：编辑模式下改站点，否则新建。</summary>
    [RelayCommand]
    private async Task SaveAsync()
    {
        var name = Name.Trim();
        var root = Root.Trim();
        if (name.Length == 0 || root.Length == 0)
        {
            StatusText = UiStrings.SiteInvalid;
            return;
        }
        var type = string.IsNullOrWhiteSpace(SiteType) ? "static" : SiteType.Trim();
        var port = Port <= 0 ? 80 : Port;

        // 界面先归一一次（协调器还会再归一次，两处同一套规则）：
        // 这样状态栏与编辑锚点用的是真实域名，而不是用户从地址栏粘进来的整串 `http://x:8080/`。
        // 端口规则也一样：域名里写明的端口优先于端口框（粘 URL 时端口框多半还是 80）。
        if (SiteAddressParser.TryParse(name, out var address, out _))
        {
            name = address.Name;
            if (address.Port is { } parsedPort)
                port = parsedPort;
        }

        if (EditingName is { Length: > 0 } original)
        {
            // 只改表单上有的字段，其余（别名/反代/重写）由协调器保留。
            var updated = await _sites.UpdateSiteAsync(original, current => current with
            {
                Name = name,
                Root = root,
                Type = type,
                Port = port,
                PhpVersion = string.IsNullOrWhiteSpace(PhpVersion) ? null : PhpVersion.Trim(),
                Ssl = current.Ssl with
                {
                    UseSsl = UseSsl,
                    AutoSsl = UseSsl,
                    // 关 SSL 就别再指向旧证书；开 SSL 且证书为空时协调器会现场签发。
                    Cert = UseSsl ? current.Ssl.Cert : string.Empty,
                    Key = UseSsl ? current.Ssl.Key : string.Empty,
                },
            }, CancellationToken.None, SkipHosts).ConfigureAwait(true);

            StatusText = updated.Succeeded
                ? string.Format(CultureInfo.CurrentCulture, UiStrings.SiteUpdated, name)
                : FailureText.TextPlain(UiStrings.SiteUpdateFailed, updated.Error);
            if (updated.Succeeded)
                EditingName = name; // 改名后锚点要跟着走（见字段注释）
            Refresh();
            return;
        }

        var result = await _sites.CreateSiteAsync(new SiteSpec
        {
            Name = name,
            Root = root,
            Type = type,
            Port = port,
            PhpVersion = string.IsNullOrWhiteSpace(PhpVersion) ? null : PhpVersion.Trim(),
            Ssl = new SiteSsl { UseSsl = UseSsl, AutoSsl = UseSsl },
        }, CancellationToken.None, SkipHosts).ConfigureAwait(true);
        StatusText = result.Succeeded
            ? string.Format(CultureInfo.CurrentCulture, UiStrings.SiteCreated, name)
            : FailureText.TextPlain(UiStrings.SiteCreateFailed, result.Error);
        Refresh();
    }

    /// <summary>删除站点（参数=站点名称；DeleteSiteAsync → 刷新）。</summary>
    /// <param name="name">站点名称。</param>
    [RelayCommand]
    private async Task DeleteAsync(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return;
        var result = await _sites.DeleteSiteAsync(name, CancellationToken.None).ConfigureAwait(true);
        StatusText = result.Succeeded
            ? string.Format(CultureInfo.CurrentCulture, UiStrings.SiteDeleted, name)
            : FailureText.TextPlain(UiStrings.SiteDeleteFailed, result.Error);
        // 删掉的正是正在编辑/查看配置的那条 → 一并退出，否则表单会停在“编辑一个不存在的站点”上。
        if (result.Succeeded && string.Equals(EditingName, name, StringComparison.OrdinalIgnoreCase))
            EditingName = null;
        if (result.Succeeded && string.Equals(ConfigSiteName, name, StringComparison.OrdinalIgnoreCase))
            CloseConfig();
        Refresh();
    }
}
