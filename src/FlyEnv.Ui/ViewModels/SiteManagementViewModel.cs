using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FlyEnv.Application.Sites;
using FlyEnv.Core.Sites;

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

    /// <summary>站点行（展示态）。</summary>
    public sealed record SiteRow(string Name, string Type, int Port, string Root);

    /// <summary>站点列表（ListSites 快照）。</summary>
    public ObservableCollection<SiteRow> Sites { get; } = new();

    /// <summary>站点类型选项。</summary>
    public IReadOnlyList<string> TypeChoices { get; } = new[] { "static", "php", "node" };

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
    public SiteManagementViewModel(ISiteAdmin sites)
    {
        _sites = sites;
        Refresh();
    }

    partial void OnEditingNameChanged(string? value)
    {
        OnPropertyChanged(nameof(IsEditing));
        OnPropertyChanged(nameof(PrimaryButtonText));
    }

    /// <summary>刷新站点列表。</summary>
    [RelayCommand]
    private void Refresh()
    {
        Sites.Clear();
        foreach (var s in _sites.ListSites())
            Sites.Add(new SiteRow(s.Name, s.Type, s.Port, s.Root));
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

        if (EditingName is { Length: > 0 } original)
        {
            // 只改表单上有的字段，其余（PHP 版本/别名/反代/重写）由协调器保留。
            var updated = await _sites.UpdateSiteAsync(original, current => current with
            {
                Name = name,
                Root = root,
                Type = type,
                Port = port,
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
        // 删掉的正是正在编辑的那条 → 退出编辑，否则表单会停在“编辑一个不存在的站点”上。
        if (result.Succeeded && string.Equals(EditingName, name, StringComparison.OrdinalIgnoreCase))
            EditingName = null;
        Refresh();
    }
}
