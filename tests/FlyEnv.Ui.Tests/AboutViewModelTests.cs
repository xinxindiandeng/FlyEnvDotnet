using FlyEnv.Application.Registry;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Ui.ViewModels;

namespace FlyEnv.Ui.Tests;

/// <summary>
/// 关于页单测（P8 界面 11）：只读统计必须与注册表一致。
/// 这一页没有交互，唯一的失败模式是「统计数字对不上」——用户拿它核对装了多少模块，
/// 数字错了比页面打不开更隐蔽，所以固定成用例。
/// </summary>
public sealed class AboutViewModelTests
{
    private static ModuleDescriptor Module(string flag, ModuleCategory category) => new()
    {
        Flag = new ModuleFlag(flag),
        Category = category,
        ImplementationType = "X",
    };

    [Fact(DisplayName = "关于页：模块数与分类数取自注册表（含重复分类只计一次）")]
    public void Counts_MatchRegistry()
    {
        var descriptors = new[]
        {
            Module("nginx", ModuleCategory.WebServer),
            Module("caddy", ModuleCategory.WebServer),
            Module("php", ModuleCategory.Language),
            Module("mysql", ModuleCategory.DataBaseServer),
        };

        var vm = new AboutViewModel(new StubRegistry(descriptors));

        vm.ModuleCount.Should().Be(4);
        vm.CategoryCount.Should().Be(3, "WebServer 出现两次但只算一个分类");
    }

    [Fact(DisplayName = "关于页：空注册表 → 0/0 且不抛（首次启动未装任何模块）")]
    public void EmptyRegistry_ReportsZero()
    {
        var vm = new AboutViewModel(new StubRegistry(Array.Empty<ModuleDescriptor>()));

        vm.ModuleCount.Should().Be(0);
        vm.CategoryCount.Should().Be(0);
    }

    [Fact(DisplayName = "关于页：版本与版权文案非空（AOT 下读程序集元数据，不能退化成空串）")]
    public void VersionAndCopyright_AreNotEmpty()
    {
        var vm = new AboutViewModel(new StubRegistry(Array.Empty<ModuleDescriptor>()));

        // 版本为空通常意味着 AppVersionInfo 走了反射路径且被裁剪 —— AOT 下的真实故障形态。
        vm.AppVersion.Should().NotBeNullOrWhiteSpace();
        vm.FrameworkVersion.Should().NotBeNullOrWhiteSpace();
        vm.Copyright.Should().NotBeNullOrWhiteSpace();
    }

    private sealed class StubRegistry : IModuleRegistry
    {
        private readonly IReadOnlyList<ModuleDescriptor> _all;
        public StubRegistry(IReadOnlyList<ModuleDescriptor> all) => _all = all;
        public IReadOnlyList<ModuleDescriptor> All => _all;
        public ModuleDescriptor? Resolve(ModuleFlag flag) => _all.FirstOrDefault(d => d.Flag == flag);
        public IReadOnlyList<ModuleFlag> LifecycleFlags() => _all.Where(d => d.IsService).Select(d => d.Flag).ToArray();
        public IReadOnlyList<ModuleFlag> QueryableFlags() => _all.Select(d => d.Flag).ToArray();
        public void RegisterExtension(ModuleDescriptor descriptor) { }
        public bool TryUnregisterExtension(ModuleFlag flag) => false;
    }
}
