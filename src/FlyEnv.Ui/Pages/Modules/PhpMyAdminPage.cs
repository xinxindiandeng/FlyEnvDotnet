using Avalonia.Controls;
using FlyEnv.Application.Packages;
using FlyEnv.Application.Sites;
using FlyEnv.Core.Platform;
using FlyEnv.Ui.ViewModels;
using FlyEnv.Ui.Views;

namespace FlyEnv.Ui.Pages.Modules;

/// <summary>
/// phpMyAdmin 一键建站扩展页（ext:phpmyadmin）。
/// 经注册表 IsExtension + Flag=MySQL 精确注入（只出现在 MySQL 模块页，不污染同分类其它数据库模块）。
/// </summary>
public sealed class PhpMyAdminPage : PageComponentBase
{
    private readonly PhpMyAdminView _view;

    /// <summary>构造扩展页。</summary>
    /// <param name="manager">软件包管理器（安装 phpMyAdmin 用）。</param>
    /// <param name="creator">建站接缝（正式实现直连 SiteCoordinator）。</param>
    /// <param name="platform">平台信息。</param>
    public PhpMyAdminPage(PackageManager manager, ISiteCreator creator, IPlatformInfo platform)
    {
        _view = new PhpMyAdminView(new PhpMyAdminViewModel(manager, creator, platform));
    }

    /// <inheritdoc />
    public override string Id => "ext:phpmyadmin";

    /// <inheritdoc />
    public override string Title => UiStrings.PmaTitle;

    /// <inheritdoc />
    /// <remarks>扩展页签不画字形（页签标题已足够），故不给图标——避免 emoji 图标随系统字体变形（FLY1511 相邻约束）。</remarks>
    public override string Icon => string.Empty;

    /// <inheritdoc />
    public override Control View => _view;
}
