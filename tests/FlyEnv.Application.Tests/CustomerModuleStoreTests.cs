using System.IO;
using System.Text.Json;
using FluentAssertions;
using FlyEnv.Application.CustomerModules;
using FlyEnv.Core.ModuleContracts;
using Xunit;

namespace FlyEnv.Application.Tests;

/// <summary>
/// 自定义模块定义持久化（customer-modules.json）：往返、缺失、损坏、坏条目过滤。
/// 决策验证：fail-closed——坏文件/坏条目只丢自己，不阻塞启动、不影响好条目。
/// </summary>
public class CustomerModuleStoreTests : IDisposable
{
    // 本用例建的临时目录：进 IDisposable 统一删（以前只建不删，%TEMP% 里攒了 180+ 个 flyenv-cust-*）。
    private readonly List<string> _dirs = new();

    /// <inheritdoc />
    public void Dispose()
    {
        foreach (var dir in _dirs)
        {
            try
            {
                if (Directory.Exists(dir))
                    Directory.Delete(dir, recursive: true);
            }
            catch (IOException)
            {
                // 句柄晚释放：残留无害，不掩盖断言失败。
            }
            catch (UnauthorizedAccessException)
            {
                // 同上。
            }
        }
        _dirs.Clear();
    }

    // 建一个本用例独占的临时目录（登记后由 Dispose 删除）。
    private string NewDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "flyenv-cust-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        _dirs.Add(dir);
        return dir;
    }
    [Fact]
    public void SaveThenLoad_round_trips_modules_and_items()
    {
        var path = TempPath();
        var module = new CustomerModuleDefinition
        {
            Id = "my-tools",
            Label = "我的工具",
            IsService = true,
            ConfigPaths = new[] { new CustomerPathEntry { Name = "conf", Path = "/etc/app.conf" } },
            Items = new[]
            {
                new CustomerModuleExecItemDefinition
                {
                    Id = "tail",
                    Name = "Tail",
                    Command = "tail -f /var/log/app.log",
                    IsService = false,
                },
            },
        };

        CustomerModuleStore.Save(path, new[] { module });
        var result = CustomerModuleStore.Load(path);

        result.FileExists.Should().BeTrue();
        result.Error.Should().BeEmpty();
        result.Modules.Should().HaveCount(1);
        var loaded = result.Modules[0];
        loaded.Id.Should().Be("my-tools");
        loaded.Label.Should().Be("我的工具");
        loaded.IsService.Should().BeTrue();
        loaded.ConfigPaths.Should().ContainSingle().Which.Path.Should().Be("/etc/app.conf");
        loaded.Items.Should().ContainSingle();
        loaded.Items[0].Command.Should().Be("tail -f /var/log/app.log");
        // 规范名派生自 Id（JsonIgnore，不入文件）。
        loaded.Flag.Name.Should().Be("my-tools");
    }

    [Fact]
    public void Load_missing_file_returns_empty_without_error()
    {
        var result = CustomerModuleStore.Load(Path.Combine(Path.GetTempPath(), "flyenv-missing-" + Guid.NewGuid().ToString("N"), "customer-modules.json"));

        result.FileExists.Should().BeFalse();
        result.Error.Should().BeEmpty();
        result.Modules.Should().BeEmpty();
    }

    [Fact]
    public void Load_corrupt_json_fails_closed()
    {
        var path = TempPath();
        File.WriteAllText(path, "{ not json");

        var result = CustomerModuleStore.Load(path);

        result.FileExists.Should().BeTrue();
        result.Error.Should().NotBeEmpty();
        result.Modules.Should().BeEmpty();
    }

    [Fact]
    public void Load_drops_invalid_id_but_keeps_valid_module()
    {
        var path = TempPath();
        WriteRaw(path, """
        {
          "version": 1,
          "modules": [
            { "id": "../evil", "label": "bad", "items": [] },
            { "id": "good-one", "label": "good", "items": [ { "id": "run", "command": "echo hi" } ] }
          ]
        }
        """);

        var result = CustomerModuleStore.Load(path);

        result.Modules.Should().ContainSingle().Which.Id.Should().Be("good-one");
        result.Issues.Should().Contain(i => i.Code == CustomerModuleIssueCode.InvalidModuleId);
    }

    [Fact]
    public void Load_drops_duplicate_module_ids_keeping_first()
    {
        var path = TempPath();
        WriteRaw(path, """
        {
          "version": 1,
          "modules": [
            { "id": "dup", "label": "first", "items": [] },
            { "id": "DUP", "label": "second", "items": [] }
          ]
        }
        """);

        var result = CustomerModuleStore.Load(path);

        // 标识规范化（大写转小写）后视为重复，保留首个。
        result.Modules.Should().ContainSingle().Which.Label.Should().Be("first");
        result.Issues.Should().Contain(i => i.Code == CustomerModuleIssueCode.DuplicateModuleId);
    }

    [Fact]
    public void Load_drops_item_without_command()
    {
        var path = TempPath();
        WriteRaw(path, """
        {
          "version": 1,
          "modules": [
            { "id": "m1", "label": "m1", "items": [ { "id": "no-cmd", "command": "   " } ] }
          ]
        }
        """);

        var result = CustomerModuleStore.Load(path);

        result.Modules.Should().BeEmpty();
        result.Issues.Should().Contain(i => i.Code == CustomerModuleIssueCode.EmptyCommand);
    }

    [Fact]
    public void Save_creates_directory_and_leaves_no_temp_file()
    {
        var dir = Path.Combine(NewDir(), "nested");
        var path = Path.Combine(dir, CustomerModuleStore.FileName);

        CustomerModuleStore.Save(path, Array.Empty<CustomerModuleDefinition>());

        File.Exists(path).Should().BeTrue();
        File.Exists(path + ".tmp").Should().BeFalse();
    }

    private string TempPath()
    {
        var dir = NewDir();
        return Path.Combine(dir, CustomerModuleStore.FileName);
    }

    private static void WriteRaw(string path, string json)
    {
        // 先用 JsonDocument 校验手写 JSON 结构，避免测试自身写错导致误判。
        using var _ = JsonDocument.Parse(json);
        File.WriteAllText(path, json);
    }
}
