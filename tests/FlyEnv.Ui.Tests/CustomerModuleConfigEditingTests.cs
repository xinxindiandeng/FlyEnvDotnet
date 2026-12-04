using System.IO;
using System.Text;
using FluentAssertions;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Ui.ViewModels;
using Xunit;

namespace FlyEnv.Ui.Tests;

/// <summary>
/// 自定义模块页「配置」页签的编辑闭环（E-1）：
/// 载入 → 改文本 → 脏标记 → 保存（原子写 + 备份）→ 还原。
/// 关键断言的商业含义：**保存按钮的可用性必须与"真有改动且文件可安全写回"严格一致**，
/// 否则用户会遇到"点了没反应"或"没改却改了文件"。
/// </summary>
public class CustomerModuleConfigEditingTests
{
    [Fact]
    public async Task Load_fills_text_info_and_clears_dirty()
    {
        using var h = new Harness("listen=80\nport=443\n");

        await h.Vm.LoadConfigCommand.ExecuteAsync(null);

        h.Vm.ConfigText.Should().Be("listen=80\nport=443\n");
        h.Vm.ConfigInfo.Should().Contain("utf-8").And.Contain("LF");
        h.Vm.ConfigSyntax.Should().Be("ini");
        h.Vm.IsConfigEditable.Should().BeTrue();
        h.Vm.IsConfigDirty.Should().BeFalse();
        h.Vm.SaveConfigCommand.CanExecute(null).Should().BeFalse("没有改动就不该能保存");
        h.Vm.ConfigWarning.Should().BeEmpty();
    }

    [Fact]
    public async Task Editing_marks_dirty_and_save_writes_file()
    {
        using var h = new Harness("x=1\n");
        await h.Vm.LoadConfigCommand.ExecuteAsync(null);

        h.Vm.ConfigText = "x=2\n";

        h.Vm.IsConfigDirty.Should().BeTrue();
        h.Vm.SaveConfigCommand.CanExecute(null).Should().BeTrue();

        await h.Vm.SaveConfigCommand.ExecuteAsync(null);

        File.ReadAllText(h.ConfigPath).Should().Be("x=2\n");
        h.Vm.IsConfigDirty.Should().BeFalse();
        h.Vm.SaveConfigCommand.CanExecute(null).Should().BeFalse();
        // 保存前后各留一份备份（本次保存的是"改前"内容）。
        File.ReadAllText(h.ConfigPath + ".bak").Should().Be("x=1\n");
    }

    [Fact]
    public async Task Status_timestamp_comes_from_injected_clock()
    {
        // 状态行的 HH:mm:ss 走可注入时钟（默认是系统时间）。
        // 这不只是为了测试好写：截图工具靠它钉住时间，否则同一页面两次渲染的像素永远不同，
        // 视觉回归基线就无从建立（每个文件都"每次都变"，门禁只能永远调阈值掩盖）。
        var frozen = new System.DateTime(2026, 12, 1, 9, 30, 0, System.DateTimeKind.Local);
        using var h = new Harness("x=1\n", () => frozen);
        await h.Vm.LoadConfigCommand.ExecuteAsync(null);

        h.Vm.ConfigText = "x=2\n";
        await h.Vm.SaveConfigCommand.ExecuteAsync(null);

        h.Vm.Status.Should().Contain("09:30:00");
    }

    [Fact]
    public async Task Revert_discards_unsaved_edits()
    {
        using var h = new Harness("keep=1\n");
        await h.Vm.LoadConfigCommand.ExecuteAsync(null);
        h.Vm.ConfigText = "keep=999\n";

        h.Vm.RevertConfigCommand.Execute(null);

        h.Vm.ConfigText.Should().Be("keep=1\n");
        h.Vm.IsConfigDirty.Should().BeFalse();
        File.ReadAllText(h.ConfigPath).Should().Be("keep=1\n", "还原不应落盘");
        h.Vm.Status.Should().Be(UiStrings.CustomerConfigReverted);
    }

    [Fact]
    public async Task Missing_file_disables_editing_and_reports_reason()
    {
        using var h = new Harness((string?)null);

        await h.Vm.LoadConfigCommand.ExecuteAsync(null);

        h.Vm.IsConfigEditable.Should().BeFalse();
        h.Vm.IsConfigDirty.Should().BeFalse();
        h.Vm.SaveConfigCommand.CanExecute(null).Should().BeFalse();
        h.Vm.Status.Should().Contain(UiStrings.CustomerLoadFailed[..4]);
    }

    [Fact]
    public async Task Non_utf8_config_is_read_only_with_warning()
    {
        using var h = new Harness(new byte[] { 0xD6, 0xD0, 0xCE, 0xC4 });

        await h.Vm.LoadConfigCommand.ExecuteAsync(null);

        h.Vm.IsConfigEditable.Should().BeFalse("非 UTF-8 写回会丢字符");
        h.Vm.ConfigWarning.Should().Be(UiStrings.CustomerConfigLossy);
        h.Vm.SaveConfigCommand.CanExecute(null).Should().BeFalse();
    }

    [Fact]
    public async Task Oversized_config_reports_size_warning()
    {
        using var h = new Harness(NewDir(), content: null);
        using (var stream = new FileStream(h.ConfigPath, FileMode.Create))
            stream.SetLength(4L * 1024 * 1024 + 8);

        await h.Vm.LoadConfigCommand.ExecuteAsync(null);

        h.Vm.IsConfigEditable.Should().BeFalse();
        h.Vm.ConfigWarning.Should().Contain("MB");
        h.Vm.ConfigText.Should().BeEmpty();
    }

    // 页签切换即载入：Selecting 另一个配置文件后文本应自动换成新文件内容。
    [Fact]
    public async Task Switching_selected_config_auto_loads_new_file()
    {
        using var h = new Harness("a=1\n");
        var second = Path.Combine(Path.GetDirectoryName(h.ConfigPath)!, "second.conf");
        await File.WriteAllTextAsync(second, "b=2\n");

        h.Vm.RefreshStates(); // 打开自动加载开关（页面切入时调用）
        await h.Vm.LoadConfigCommand.ExecuteAsync(null);
        h.Vm.SelectedConfig = new CustomerPathOption("second", second);

        // 自动加载是即发即忘，这里等它落到 VM（取消令牌未触发，只等一次异步完成）。
        // 预算 5s 而不是 1s：全量并行（5 个测试程序集 + Contract 用例起进程）时，
        // Task.Delay 的实际间隔与线程池调度都会被拉长，1s 预算实测会偶发超时——
        // 断言不变，只把"等多久"放宽，避免把调度抖动误判成功能回归。
        for (var i = 0; i < 250 && h.Vm.ConfigText != "b=2\n"; i++)
            await Task.Delay(20);

        h.Vm.ConfigText.Should().Be("b=2\n");
    }

    private sealed class Harness : IDisposable
    {
        private readonly string _dir;
        private readonly CustomerModuleDefinition _module;

        public Harness(string? content, System.Func<System.DateTime>? clock = null) : this(NewDir(), content, clock: clock) { }

        public Harness(byte[] bytes) : this(NewDir(), null, bytes) { }

        public Harness(string dir, string? content, byte[]? bytes = null, System.Func<System.DateTime>? clock = null)
        {
            _dir = dir;
            ConfigPath = Path.Combine(dir, "app.conf");
            if (bytes is not null)
                File.WriteAllBytes(ConfigPath, bytes);
            else if (content is not null)
                File.WriteAllText(ConfigPath, content, new UTF8Encoding(false));

            _module = new CustomerModuleDefinition
            {
                Id = "demo",
                Label = "Demo",
                ConfigPaths = new[] { new CustomerPathEntry { Name = "app", Path = ConfigPath } },
                Items = Array.Empty<CustomerModuleExecItemDefinition>(),
            };
            Vm = new CustomerModuleViewModel(_module, runtime: null, terminal: null, clock: clock);
        }

        public string ConfigPath { get; }

        public CustomerModuleViewModel Vm { get; }

        public void Dispose()
        {
            Vm.Dispose();
            try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
        }

        private static string NewDir()
        {
            var dir = Path.Combine(Path.GetTempPath(), "flyenv-vmcfg-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    private static string NewDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "flyenv-vmcfg-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }
}
