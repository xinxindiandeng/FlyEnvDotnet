using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FlyEnv.Application.Logging;

namespace FlyEnv.Ui.ViewModels;

/// <summary>
/// 审计查询视图模型（A9 / X4 P4 步骤 5，验收 8）。
/// 过滤条件（类别/模块/回看）→ IAuditQuery 查询 → 行装载。
/// 时间显示转本地时区（用户视角）；完整原文在审计文件（本页只读展示）。
/// </summary>
public sealed partial class AuditQueryViewModel : ObservableObject
{
    /// <summary>回看窗口选项（Minutes=0 表示不限时间）。</summary>
    public sealed record LookbackOption(string Text, int Minutes);

    /// <summary>审计结果行（展示态：时间/类别/模块/动作/明细）。</summary>
    public sealed record AuditRow(string At, string Category, string Module, string Action, string Detail);

    private readonly IAuditQuery _query;

    /// <summary>构造审计查询 VM。</summary>
    /// <param name="query">审计查询（A9 数据面）。</param>
    /// <param name="moduleNames">模块名选项（组合根注入注册模块全集）。</param>
    public AuditQueryViewModel(IAuditQuery query, IReadOnlyList<string> moduleNames)
    {
        _query = query;
        ModuleOptions.Add(UiStrings.AuditAll);
        foreach (var name in moduleNames)
            ModuleOptions.Add(name);
        SelectedModule = ModuleOptions[0];
        SelectedCategory = CategoryOptions[0];
        SelectedLookback = LookbackOptions[^1];
    }

    /// <summary>类别选项（"全部" + 六类枚举名；AOT 安全泛型枚举 API）。</summary>
    public ObservableCollection<string> CategoryOptions { get; } = PrependAll(Enum.GetNames<AuditCategory>());

    /// <summary>模块选项（"全部" + 注册模块名）。</summary>
    public ObservableCollection<string> ModuleOptions { get; } = new();

    /// <summary>回看窗口选项（15 分钟 / 1 小时 / 6 小时 / 全部）。</summary>
    public IReadOnlyList<LookbackOption> LookbackOptions { get; } = new[]
    {
        new LookbackOption(string.Format(System.Globalization.CultureInfo.CurrentCulture, UiStrings.DiagMinutes, 15), 15),
        new LookbackOption(string.Format(System.Globalization.CultureInfo.CurrentCulture, UiStrings.DiagMinutes, 60), 60),
        new LookbackOption(string.Format(System.Globalization.CultureInfo.CurrentCulture, UiStrings.DiagMinutes, 360), 360),
        new LookbackOption(UiStrings.AuditAll, 0),
    };

    /// <summary>查询结果行。</summary>
    public ObservableCollection<AuditRow> Rows { get; } = new();

    /// <summary>当前选中行（详情面板数据源；null=未选中）。</summary>
    [ObservableProperty]
    private AuditRow? _selectedRow;

    /// <summary>选中的类别过滤（"全部"=不过滤）。</summary>
    [ObservableProperty]
    private string _selectedCategory = string.Empty;

    /// <summary>选中的模块过滤（"全部"=不过滤）。</summary>
    [ObservableProperty]
    private string _selectedModule = string.Empty;

    /// <summary>选中的回看窗口。</summary>
    [ObservableProperty]
    private LookbackOption _selectedLookback = null!;

    /// <summary>状态文本（条数/错误）。</summary>
    [ObservableProperty]
    private string _statusText = string.Empty;

    /// <summary>执行查询（按当前过滤条件）。</summary>
    [RelayCommand]
    public async Task QueryAsync(CancellationToken ct)
    {
        try
        {
            var filter = new AuditQueryFilter
            {
                Category = SelectedCategory == UiStrings.AuditAll
                    ? null
                    : Enum.Parse<AuditCategory>(SelectedCategory),
                Module = SelectedModule == UiStrings.AuditAll ? null : SelectedModule,
                Lookback = SelectedLookback.Minutes > 0 ? TimeSpan.FromMinutes(SelectedLookback.Minutes) : null,
            };
            var events = await _query.QueryAsync(filter, ct).ConfigureAwait(false);

            Rows.Clear();
            foreach (var evt in events)
            {
                Rows.Add(new AuditRow(
                    evt.At.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.CurrentCulture),
                    evt.Category.ToString(), evt.Module, evt.Action, evt.Detail));
            }

            StatusText = Rows.Count == 0
                ? UiStrings.AuditNoMatch
                : string.Format(System.Globalization.CultureInfo.CurrentCulture, UiStrings.AuditRows, Rows.Count);
        }
        catch (OperationCanceledException)
        {
            throw; // 取消不是错误（关停中）。
        }
        catch (Exception ex)
        {
            StatusText = string.Format(System.Globalization.CultureInfo.CurrentCulture, UiStrings.AuditQueryFailed, ex.Message);
        }
    }

    // 选项集合前置「全部」（枚举名直出：审计六类为受控词汇，无需本地化）。
    private static ObservableCollection<string> PrependAll(IReadOnlyList<string> names)
    {
        var list = new ObservableCollection<string> { UiStrings.AuditAll };
        foreach (var name in names)
            list.Add(name);
        return list;
    }
}
