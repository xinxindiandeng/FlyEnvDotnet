using System.IO;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Ui.ViewModels;

namespace FlyEnv.Ui.Tests;

/// <summary>
/// 「本地装没装」判据（决定模块页要不要摆配置/日志/扩展页签）。
/// 三条边界必须钉住：没有版本目录=没装、有版本目录=已装、<b>宿主没给目录=按已装</b>（fail-open）。
/// 最后一条不是随手写的默认值：判不出来就把功能藏掉，用户会以为功能消失且没有任何解释。
/// </summary>
public sealed class ModuleInstallProbeTests : IDisposable
{
    private static readonly ModuleFlag Nginx = new("nginx");

    private readonly string _modulesDir = Path.Combine(
        Path.GetTempPath(), "flyenv-probe-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_modulesDir))
                Directory.Delete(_modulesDir, recursive: true);
        }
        catch (IOException)
        {
            // 句柄晚释放：残留无害。
        }
    }

    [Fact(DisplayName = "模块目录都不存在 → 未安装")]
    public void MissingModuleDir_NotInstalled()
    {
        Directory.CreateDirectory(_modulesDir);

        ModuleInstallProbe.IsInstalled(_modulesDir, Nginx).Should().BeFalse();
    }

    [Fact(DisplayName = "模块目录在但没有任何版本子目录（装到一半/已删干净）→ 未安装")]
    public void EmptyModuleDir_NotInstalled()
    {
        Directory.CreateDirectory(Path.Combine(_modulesDir, "nginx"));

        ModuleInstallProbe.IsInstalled(_modulesDir, Nginx).Should().BeFalse();
    }

    [Fact(DisplayName = "有版本目录 → 已安装")]
    public void VersionDirPresent_Installed()
    {
        Directory.CreateDirectory(Path.Combine(_modulesDir, "nginx", "1.28.3"));

        ModuleInstallProbe.IsInstalled(_modulesDir, Nginx).Should().BeTrue();
    }

    [Fact(DisplayName = "宿主未提供模块目录（空串）→ 按已安装处理（fail-open）")]
    public void UnknownModulesDir_AssumesInstalled()
    {
        ModuleInstallProbe.IsInstalled(string.Empty, Nginx).Should().BeTrue();
        ModuleInstallProbe.IsInstalled("   ", Nginx).Should().BeTrue();
    }

    [Fact(DisplayName = "只认本模块：别的模块装了不算")]
    public void OtherModuleInstalled_NotCounted()
    {
        Directory.CreateDirectory(Path.Combine(_modulesDir, "php", "8.4.28"));

        ModuleInstallProbe.IsInstalled(_modulesDir, Nginx).Should().BeFalse();
        ModuleInstallProbe.IsInstalled(_modulesDir, new ModuleFlag("php")).Should().BeTrue();
    }
}
