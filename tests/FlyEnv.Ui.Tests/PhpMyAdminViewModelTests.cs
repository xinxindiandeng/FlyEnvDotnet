using System.Globalization;
using System.IO;

using FlyEnv.Application.Concurrency;
using FlyEnv.Application.Events;
using FlyEnv.Application.Logging;
using FlyEnv.Application.Packages;
using FlyEnv.Application.Sites;
using FlyEnv.Core.Errors;
using FlyEnv.Core.ExtensionContracts;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.PackageContracts;
using FlyEnv.Core.Sites;
using FlyEnv.Core.ValueObjects;
using FlyEnv.Infrastructure.Platform;
using FlyEnv.Ui;
using FlyEnv.Ui.ViewModels;

namespace FlyEnv.Ui.Tests;

/// <summary>
/// phpMyAdmin 一键建站视图模型测试（ext:phpmyadmin 的数据面）。
///
/// 用真实 PackageComposition（内置源注入空实现 → 纯离线，包索引写临时目录）+ 一个记录型
/// <see cref="ISiteCreator"/> 替身：VM 的判断（装了没、有没有 PHP、域名合法否、参数透传）
/// 全部可测，且不必为了三条断言造一个 nginx 网关。
/// </summary>
public sealed class PhpMyAdminViewModelTests
{
    private static readonly ModuleFlag PmaFlag = new(PackageConventions.PhpMyAdminPackage);

    [Fact(DisplayName = "未安装：刷新提示先装 phpMyAdmin，建站被拦在协调器之前")]
    public async Task Refresh_WithoutPackages_ReportsMissingAndDoesNotCreateSite()
    {
        using var fx = new Fixture();
        var vm = fx.NewViewModel();

        await vm.RefreshCommand.ExecuteAsync(null);
        vm.HasInstalled.Should().BeFalse();
        vm.HasPhp.Should().BeFalse();
        vm.StatusText.Should().Be(UiStrings.PmaNoInstalled);

        await vm.CreateSiteCommand.ExecuteAsync(null);
        fx.Creator.Calls.Should().BeEmpty("没装 phpMyAdmin 就建站，只会得到一个指向不存在目录的站点");
        // 点按钮后要说清为什么不能建（这里只断言"确实换了原因文案"，具体措辞归 Application 层的测试）。
        vm.StatusText.Should().NotBe(UiStrings.PmaNoInstalled).And.Contain("phpMyAdmin");
        vm.StatusText.Should().NotStartWith("app.", "未注册 key 才会原样返回");
    }

    [Fact(DisplayName = "已装 phpMyAdmin 但无 PHP：刷新提示先装 PHP，建站被拦")]
    public async Task Refresh_WithPmaButNoPhp_ReportsPhpRequired()
    {
        using var fx = new Fixture();
        await fx.RegisterInstalledAsync(PmaFlag, "5.2.3");
        var vm = fx.NewViewModel();

        await vm.RefreshCommand.ExecuteAsync(null);
        vm.HasInstalled.Should().BeTrue();
        vm.HasPhp.Should().BeFalse();
        vm.StatusText.Should().Be(UiStrings.PmaNoPhp);

        await vm.CreateSiteCommand.ExecuteAsync(null);
        fx.Creator.Calls.Should().BeEmpty();
        vm.StatusText.Should().NotBe(UiStrings.PmaNoPhp).And.Contain("PHP");
    }

    [Fact(DisplayName = "齐全：建站交给协调器，域名/端口/PHP 版本/根目录逐项透传")]
    public async Task CreateSite_WithEverything_PassesSpecThrough()
    {
        using var fx = new Fixture();
        var pmaDir = await fx.RegisterInstalledAsync(PmaFlag, "5.2.3");
        await fx.RegisterInstalledAsync(ModuleFlags.Php, "8.4.28");
        var vm = fx.NewViewModel();

        await vm.RefreshCommand.ExecuteAsync(null);
        vm.SelectedExtractDir.Should().Be(pmaDir);
        vm.RootLabel.Should().Contain(pmaDir);

        vm.Domain = "pma.test";
        vm.Port = 8080;
        await vm.CreateSiteCommand.ExecuteAsync(null);

        var call = fx.Creator.Calls.Should().ContainSingle().Subject;
        call.SkipHosts.Should().BeFalse();
        call.Site.Name.Should().Be("pma.test");
        call.Site.Port.Should().Be(8080);
        call.Site.Type.Should().Be("php");
        call.Site.PhpVersion.Should().Be("8.4.28");
        call.Site.Root.Should().Be(pmaDir);
        vm.StatusText.Should().Be(string.Format(
            CultureInfo.CurrentCulture, UiStrings.PmaCreated, "pma.test", 8080));
    }

    [Fact(DisplayName = "勾选跳过 hosts：开关透传到协调器（无管理员权限时的必要出路）")]
    public async Task CreateSite_WithSkipHosts_PassesFlagThrough()
    {
        using var fx = new Fixture();
        await fx.RegisterInstalledAsync(PmaFlag, "5.2.3");
        await fx.RegisterInstalledAsync(ModuleFlags.Php, "8.4.28");
        var vm = fx.NewViewModel();
        await vm.RefreshCommand.ExecuteAsync(null);

        vm.SkipHosts = true;
        await vm.CreateSiteCommand.ExecuteAsync(null);

        fx.Creator.Calls.Should().ContainSingle().Which.SkipHosts.Should().BeTrue();
    }

    [Fact(DisplayName = "非法域名：不触达协调器，状态给可读原因")]
    public async Task CreateSite_WithInvalidDomain_DoesNotCallCoordinator()
    {
        using var fx = new Fixture();
        await fx.RegisterInstalledAsync(PmaFlag, "5.2.3");
        await fx.RegisterInstalledAsync(ModuleFlags.Php, "8.4.28");
        var vm = fx.NewViewModel();
        await vm.RefreshCommand.ExecuteAsync(null);

        vm.Domain = "bad domain";
        await vm.CreateSiteCommand.ExecuteAsync(null);

        fx.Creator.Calls.Should().BeEmpty();
        vm.StatusText.Should().NotBeNullOrWhiteSpace();
        vm.StatusText.Should().NotStartWith("ui.", "未注册 key 才会原样返回");
    }

    [Fact(DisplayName = "协调器失败：状态栏给错误码，真实原因进详情（策略②）")]
    public async Task CreateSite_WhenCoordinatorFails_ShowsCodeAndKeepsReasonAsDetail()
    {
        using var fx = new Fixture();
        await fx.RegisterInstalledAsync(PmaFlag, "5.2.3");
        await fx.RegisterInstalledAsync(ModuleFlags.Php, "8.4.28");
        fx.Creator.Result = OperationResult.Fail(new ErrorEnvelope
        {
            Code = new ErrorCode("app.site.confTestFailed"),
            Message = "nginx conf 校验失败：duplicate server name",
        });
        var vm = fx.NewViewModel();
        await vm.RefreshCommand.ExecuteAsync(null);

        await vm.CreateSiteCommand.ExecuteAsync(null);

        // 状态栏不再出现中文长诊断（非中文用户会看到"界面母语、报错中文"），
        // 但真实原因不能丢：它必须挂在详情上（悬停可见）并落日志。
        vm.StatusText.Should().Contain("app.site.confTestFailed", "状态栏要给可检索的错误码");
        vm.StatusText.Should().NotContain("duplicate server name", "状态栏不承载诊断正文");
        vm.StatusDetail.Should().Contain("duplicate server name", "完整原因必须留在详情里");
    }

    [Fact(DisplayName = "版本列表按语义版本降序：5.10.0 排在 5.9.0 之前（字符串排序会排反）")]
    public async Task Refresh_SortsVersionsSemantically()
    {
        using var fx = new Fixture();
        await fx.RegisterInstalledAsync(PmaFlag, "5.9.0");
        await fx.RegisterInstalledAsync(PmaFlag, "5.10.0");
        var vm = fx.NewViewModel();

        await vm.RefreshCommand.ExecuteAsync(null);

        vm.InstalledVersions.Should().Equal("5.10.0", "5.9.0");
        vm.SelectedVersion.Should().Be("5.10.0");
    }

    /// <summary>
    /// 测试夹具：离线包组合（空内置源）+ 记录型建站替身。每个用例独占临时目录，
    /// 结束时整体删除（不往用户 %TEMP% 留残渣，见 docs/目录与清理契约.md）。
    /// </summary>
    private sealed class Fixture : IDisposable
    {
        private readonly string _root;
        private readonly PackageComposition _composition;
        private readonly BackgroundTaskRegistry _registry;

        public Fixture()
        {
            _root = Path.Combine(Path.GetTempPath(), "pma-vm-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_root);
            _registry = new BackgroundTaskRegistry();
            var events = new EventBus(LoggingBootstrapper.Configure(), _registry);
            _composition = PackageComposition.Build(
                new PathConfiguration(_root), events, customSources: null, builtinSource: new EmptySource());
            Creator = new RecordingSiteCreator();
        }

        public RecordingSiteCreator Creator { get; }

        public PhpMyAdminViewModel NewViewModel()
            => new(_composition.Manager, Creator, _composition.Platform);

        /// <summary>登记一个「已安装」条目（解压目录真实创建，供计划器的目录判据通过）。</summary>
        public async Task<string> RegisterInstalledAsync(ModuleFlag flag, string version)
        {
            var dir = Path.Combine(_root, "modules", flag.Name, version);
            Directory.CreateDirectory(dir);
            await _composition.Store.RegisterAsync(new PackageIndexEntry
            {
                Identity = PackageManager.BuildIdentity(flag, version, _composition.Platform),
                State = PackageState.Installed,
                ExtractDir = dir,
            }, CancellationToken.None);
            return dir;
        }

        public void Dispose()
        {
            _composition.Dispose();
            try
            {
                if (Directory.Exists(_root))
                    Directory.Delete(_root, recursive: true);
            }
            catch (IOException)
            {
                // 索引文件句柄晚释放：残留临时目录无害，不掩盖真正的断言失败。
            }
        }

        /// <summary>空内置源：离线链路，杜绝在线源可达性影响断言。</summary>
        private sealed class EmptySource : IPackageSource
        {
            public string SourceId => "builtin.empty";
            public PackageSourceKind Kind => PackageSourceKind.OneEnvApi;
            public ValueTask<IReadOnlyList<OnlineVersionItem>> FetchVersionsAsync(
                PackageQuery query, CancellationToken ct)
                => ValueTask.FromResult<IReadOnlyList<OnlineVersionItem>>(Array.Empty<OnlineVersionItem>());
        }

        /// <summary>记录型建站替身：只记下调用参数，默认成功。</summary>
        public sealed class RecordingSiteCreator : ISiteCreator
        {
            public List<(SiteSpec Site, bool SkipHosts)> Calls { get; } = new();

            public OperationResult Result { get; set; } = OperationResult.Ok();

            public Task<OperationResult> CreateAsync(SiteSpec site, bool skipHosts, CancellationToken ct)
            {
                Calls.Add((site, skipHosts));
                return Task.FromResult(Result);
            }
        }
    }
}
