using FlyEnv.Application.TextFiles;
using FlyEnv.Ui.ViewModels;

namespace FlyEnv.Ui.Tests;

/// <summary>
/// 配置编辑器的大文件预警：三档提示必须互斥且优先级正确。
/// 为什么值得单测：这三档是"用户能不能编辑、要不要担心卡顿"的唯一线索，
/// 判错档位的后果是——要么把可编辑文件误锁成只读，要么让用户对着几 MB 文本
/// 一无所知地等界面卡住。
/// </summary>
public sealed class CustomerConfigWarningTests
{
    private const long LargeWarnThreshold = 512 * 1024;

    [Fact(DisplayName = "预警：超过 4 MiB 未加载 → 提示文件过大已跳过加载")]
    public void TooLarge_ReportsSkipped()
    {
        var snapshot = new ConfigFileSnapshot
        {
            Path = "big.log",
            ByteLength = ConfigTextFile.MaxBytes + 1,
            TooLarge = true,
        };

        var warning = CustomerModuleViewModel.BuildConfigWarning(snapshot);

        warning.Should().Contain("跳过加载");
        warning.Should().Contain(ConfigTextFile.FormatSize(snapshot.ByteLength));
    }

    [Fact(DisplayName = "预警：非 UTF-8（读取已丢字符）→ 提示只读，优先于大文件提示")]
    public void LossyEncoding_TakesPrecedenceOverLarge()
    {
        var snapshot = new ConfigFileSnapshot
        {
            Path = "gbk.conf",
            ByteLength = LargeWarnThreshold * 4, // 同时"很大"
            HadInvalidBytes = true,
        };

        var warning = CustomerModuleViewModel.BuildConfigWarning(snapshot);

        // 非 UTF-8 是"不能保存"，比"可能卡顿"更严重，必须先说。
        warning.Should().Be(UiStrings.CustomerConfigLossy);
    }

    [Fact(DisplayName = "预警：512 KB 以上可编辑文件 → 提示可能卡顿（不是禁止编辑）")]
    public void LargeEditable_WarnsAboutLag()
    {
        var snapshot = new ConfigFileSnapshot
        {
            Path = "medium.conf",
            ByteLength = LargeWarnThreshold + 1,
        };

        var warning = CustomerModuleViewModel.BuildConfigWarning(snapshot);

        warning.Should().Contain("卡顿");
        snapshot.CanEdit.Should().BeTrue("预警不等于只读，用户仍可选择继续编辑");
    }

    [Fact(DisplayName = "预警：512 KB 及以下 → 无提示（正常配置文件不该看到任何警告）")]
    public void SmallFile_NoWarning()
    {
        var snapshot = new ConfigFileSnapshot
        {
            Path = "nginx.conf",
            ByteLength = LargeWarnThreshold,
        };

        CustomerModuleViewModel.BuildConfigWarning(snapshot).Should().BeEmpty();
    }
}
