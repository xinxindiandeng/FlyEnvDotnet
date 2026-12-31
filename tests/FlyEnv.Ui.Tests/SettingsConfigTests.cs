using System.IO;
using FlyEnv.Ui.ViewModels;

namespace FlyEnv.Ui.Tests;

/// <summary>
/// 设置页「全局配置」分区单测：打开 / 保存 / 载入默认 / 另存为。
/// 核心约束是 **JSON 非法必须拒绝落盘** —— 全局配置写坏了会让下次启动直接起不来，
/// 这比「保存失败」严重得多，所以每条保存路径都要单独验证。
/// </summary>
public sealed class SettingsConfigTests
{
    private const string ConfigPath = "config.json";

    private sealed class MemoryFiles
    {
        public readonly Dictionary<string, string> Files = new();
        public Task<string> Read(string path, CancellationToken ct)
            => Task.FromResult(Files.TryGetValue(path, out var text) ? text : "{}");
        public Task Write(string path, string text, CancellationToken ct)
        {
            Files[path] = text;
            return Task.CompletedTask;
        }
    }

    private static SettingsViewModel NewVm(MemoryFiles io)
        => new("logs", "settings.json", ConfigPath, io.Read, io.Write, null, load: false);

    [Fact(DisplayName = "打开配置：读入文件内容并提示路径")]
    public async Task Open_LoadsFileContent()
    {
        var io = new MemoryFiles();
        io.Files[ConfigPath] = """{"port":8080}""";
        var vm = NewVm(io);

        await vm.OpenConfigCommand.ExecuteAsync(null);

        vm.ConfigText.Should().Be("""{"port":8080}""");
        vm.StatusText.Should().Contain(ConfigPath);
    }

    [Fact(DisplayName = "打开配置：读失败 → 回退空对象占位（不留上一次的旧内容）")]
    public async Task Open_ReadThrows_FallsBackToEmptyObject()
    {
        var vm = new SettingsViewModel("logs", "settings.json", ConfigPath,
            (_, _) => throw new IOException("gone"), (_, _, _) => Task.CompletedTask, null, load: false);
        vm.ConfigText = """{"stale":true}""";

        await vm.OpenConfigCommand.ExecuteAsync(null);

        vm.ConfigText.Should().Be("{}", "读失败时保留旧内容会让人误以为那就是磁盘上的配置");
        vm.StatusText.Should().Contain(nameof(IOException));
        vm.StatusText.Should().NotContain("gone");
    }

    [Fact(DisplayName = "保存配置：合法 JSON 写入文件")]
    public async Task Save_ValidJson_Writes()
    {
        var io = new MemoryFiles();
        var vm = NewVm(io);
        vm.ConfigText = """{"port":9000,"debug":true}""";

        await vm.SaveConfigCommand.ExecuteAsync(null);

        io.Files[ConfigPath].Should().Be("""{"port":9000,"debug":true}""");
        vm.StatusText.Should().Contain(ConfigPath);
    }

    [Fact(DisplayName = "保存配置：非法 JSON 拒绝落盘（否则下次启动直接起不来）")]
    public async Task Save_InvalidJson_DoesNotWrite()
    {
        var io = new MemoryFiles();
        io.Files[ConfigPath] = """{"port":8080}"""; // 磁盘上已有的好配置
        var vm = NewVm(io);
        vm.ConfigText = """{"port": 9000,,,}"""; // 手滑多打逗号

        await vm.SaveConfigCommand.ExecuteAsync(null);

        io.Files[ConfigPath].Should().Be("""{"port":8080}""", "非法 JSON 不能覆盖掉可用配置");
        vm.ConfigText.Should().Contain(",,");
        vm.StatusText.Should().NotContain("已保存");
    }

    [Fact(DisplayName = "载入默认：填入空对象并提示")]
    public void LoadDefault_FillsEmptyObject()
    {
        var vm = NewVm(new MemoryFiles());
        vm.ConfigText = """{"port":8080}""";

        vm.LoadDefaultConfigCommand.Execute(null);

        vm.ConfigText.Should().Be("{}");
        vm.StatusText.Should().Be(UiStrings.SettingsConfigDefault);
    }

    [Fact(DisplayName = "另存为：合法 JSON 写到目标路径（原配置不动）")]
    public async Task SaveAs_ValidJson_WritesTarget()
    {
        var io = new MemoryFiles();
        var vm = NewVm(io);
        vm.ConfigText = """{"port":7000}""";

        await vm.SaveConfigAsAsync("C:/exports/config.json");

        io.Files["C:/exports/config.json"].Should().Be("""{"port":7000}""");
        io.Files.ContainsKey(ConfigPath).Should().BeFalse("另存为不该顺手改原配置");
    }

    [Fact(DisplayName = "另存为：非法 JSON 不写任何文件")]
    public async Task SaveAs_InvalidJson_WritesNothing()
    {
        var io = new MemoryFiles();
        var vm = NewVm(io);
        vm.ConfigText = "not json at all";

        await vm.SaveConfigAsAsync("C:/exports/config.json");

        io.Files.Should().NotContainKey("C:/exports/config.json");
        vm.StatusText.Should().NotBeNullOrWhiteSpace();
    }
}
